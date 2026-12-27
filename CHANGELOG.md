# Changelog

## 4.7.14
- **The file shelf slides out for every drag.** It had two ways to notice a drag, and once the first one worked, the second was turned off for good. On some computers dragging a file from the desktop was then never noticed, while dragging from a window was. Both work all the time now
- The shelf also reacts along the whole bottom edge of the taskbar's screen, not only in the middle, when a file is dragged straight onto the taskbar, and when the cursor slips onto a monitor below
- Versions can have a fourth number for small fixes, e.g. 4.7.14.1

## 4.7.13
- **The file shelf works with a monitor below the main one.** A hidden taskbar lies almost entirely beyond the edge of its screen, on the monitor underneath, so the shelf opened there and did not react to files dragged to the taskbar. It now stays on the taskbar's screen and uses that screen's scale
- The same fix for everything else tied to the taskbar: Watted readings no longer move to the monitor below when the taskbar hides. A video or game in full screen on another monitor no longer hides the readings and the shelf or stops the clock
- **Opening Watted's quick settings or calendar closes the Start menu**, as in Windows

## 4.7.12
- **Day and month names follow Watted's language everywhere.** With Watted in English on a Polish Windows, the calendar above the taskbar still had Polish names. The time format and the first day of the week stay as in Windows
- The window is called just "Watted" now, and the installer describes what Watted is today
- New project page: README, a page with all features and fresh screenshots

## 4.7.11
- **File shelf on the desktop.** A widget that shows the same files as the shelf above the taskbar: what you put on one is on the other. It also works without the shelf above the taskbar
- **Folder widgets:** Downloads or any other folder, up to eight of them. Newest files first, the wheel scrolls to older ones, clicking the name opens the folder. "Pinned" showing a folder turns into such a widget and keeps its place
- **Files can be dragged into these widgets and out of them**, to and from Explorer, the browser, messages and between the widgets. Dropping on a folder widget copies or moves the file the way Explorer does, dropping on a folder inside a widget puts the file there. This replaces dragging out from 4.7.1: widgets with files are now drawn by the small shelf program, which runs without administrator rights
- **The dock no longer trembles** with certain numbers of icons. On scaled displays (150%, 175%) Windows can round positions in a way that Watted kept correcting, so the clock and icons moved by a pixel all the time

## 4.7.1
- **The auto-hidden taskbar and dock slide out again every time with the file shelf turned on.** On Windows builds that do not report dragging, the shelf kept an invisible strip in the middle of the bottom edge of the screen, exactly where Windows waits for the cursor. The strip is gone; the shelf now looks at the bottom of the screen only while you are dragging something, and it slides out earlier
- **Files can be dragged out of the Pinned widget** to a folder, a browser, a message, the file shelf or any other program. Items of a watched folder (for example Downloads) behave as in Explorer, so they can also be moved; pinned files stay where they are and the target gets a copy. Inside the widget moving a tile still changes the order

## 4.7.0
- **The Appearance page is laid out by where things are on the screen**, in five groups:
  - Theme: Sets, Style and colors (Watted's style, accent and the light and dark mode of Windows are now in one place)
  - Taskbar: Shape, Icons and buttons (the Start button, search, app icons), Clock and tray, Watted readings (the widget and the tray icon), File shelf
  - Start and desktop: Start menu, Wallpaper and icons, Widgets
  - Screen: Volume and brightness, In-game overlay, OLED protection
  - Windows: Windows and files, Watted window (also "Always on top", moved from Settings)
- **Highlighted fields instead of sliders and small switches.** Sizes, rounding, margins and opacity are picked with one click, options are tiles that light up. A value you had set before that is not on the list keeps its own field. Roundings that would look the same on your taskbar are not listed
- **Icons and buttons has a preview** that also shows search and Task View. The wallpaper has a preview with the chosen fit
- **First start asks only for the theme color.** Everything else waits under Appearance
- The list of sections fits in the window without scrolling

## 4.6.1
- **OLED protection has two separate switches:** one for shifting the taskbar, widgets and overlay, the other for the black screen with a clock. Each works without the other. What you had on in 4.6.0 stays on
- **Dock, Island and Floating always use Watted's clock, Wi-Fi, sound and battery icons and their panels.** On these shapes the clock is not where Windows puts it, and the Windows panels opened in the corner of the screen, away from it. Your choice for the Windows-shaped bar is kept and comes back with it

## 4.6.0
- **OLED protection** (Appearance > OLED protection): the taskbar, desktop widgets and the overlay shift by a few pixels every few minutes, and after a chosen time without mouse or keyboard the screen goes black with a clock that changes place every minute. It stays off during videos, video calls, full-screen games and presentations. While the black screen is up, widgets and sensors rest too
- **New desktop widgets:**
  - Pinned: files, folders and programs as tiles. Drag them onto the widget from Explorer, click to open, move a tile to reorder. It can also show the newest items of a folder, for example Downloads. Things open with normal rights, not as administrator
  - Note: type right on the desktop, it saves itself
  - Countdown: days left to a date you pick
  - Photo: one picture in a frame that follows its proportions
- **File shelf** (Appearance > File shelf): drag files towards the taskbar and a shelf slides out. They wait there until you pull them out in another folder or program, one by one or all at once. Files stay where they are until then. The shelf is a separate small program without administrator rights, because Windows does not let files be dragged into administrator windows; it runs only while the shelf is turned on
- **Ready-made sets** (Appearance > Sets): taskbar, Start menu, colours, wallpaper, widgets and the volume bar matched to each other, with a preview. Choose which parts to change; one button brings back the look from before. Wallpapers are drawn by Watted in your screen's size. Your own saved looks (formerly look profiles in Settings) are in the same place

## 4.5.1
- The auto-hidden dock slides in the way Windows does it again, without the extra animation from 4.5.0

## 4.5.0
- **Clock and quick settings panels grow out of the taskbar.** They start where you clicked, stretch into the full panel and fold back the same way. The days of the month come in as a wave, rows one after another
- Wi-Fi, Bluetooth and sound pages slide in from the side and the panel glides to its new height instead of jumping. The same goes for lists that load later and for events of the picked day
- Changing the month slides the days up or down; switches in the panel slide too
- **Auto-hidden dock:** when it slides in, it springs up to its full size (Windows 11). Turning off animations in Appearance > Style turns all of this off

## 4.4.1
- **Options that change nothing are now hidden**, everywhere in the app. With the dock the widget has one place, by the clock, so there is nothing to choose; icon alignment and the "Show desktop" corner are hidden too. Options for other displays show up only when there is more than one, and options of things that are turned off are hidden instead of greyed out
- **Dock:** quick settings and notifications of Windows open over the dock instead of in the corner of the screen
- The widget on the taskbar no longer blinks when any taskbar option changes
- **No more location icon on the taskbar** when opening the Wi-Fi and battery panel. Since Windows 11 24H2 asking for the name of the connected Wi-Fi counts as using location; Watted now takes it from the Windows network list. Windows still shows the icon while the list of nearby networks is open
- Tools > Network: full Wi-Fi details are read once per connection instead of every 2 seconds, and without location access the name, signal and speed are still shown

## 4.4.0
- **Taskbar changes now live inside the taskbar (Windows 11).** Until now Watted laid its own small windows over the bar, so with auto-hide the old clock or the Windows logo showed up for a moment before being covered. The shape, clock, widget and Start icon are now parts of the taskbar itself: they slide and hide with it and are there from the first frame
  - Explorer loads the same small Watted library the Start menu uses. Icons, menus, thumbnails and drag and drop stay the ones from Windows
  - when Watted closes, or is ended abruptly, the taskbar goes back to the Windows look at once, without restarting Explorer
  - if Explorer closes twice right after the changes, they turn themselves off and Appearance shows a message with a button to try again
- **New dock:** one rectangle in the middle of the screen, icons on the left, clock on the right. It works with any number of icons and grows and shrinks with them. It can use the Windows tray or Watted's
- **Start icon:** the Windows logo no longer shows through, also while the Start menu is open. Hover and press highlights come from Windows
- Island: Windows widgets button shares the background with the icons
- Widget: three places (by the clock, after the app icons, at the left edge) instead of five; items are no longer split over both sides of the icons, and it cannot be dragged with the mouse any more
- Rounding starts at 12 px instead of 24, which turned the bar into an oval. A value you set yourself stays
- Less work in the background: no more measuring where the icons are, no windows kept on top and no reading of colours from the screen
- Windows 10 and Windows on ARM keep the floating shape and the widget; island, dock, Watted's clock and the Start icon need Windows 11 on x64

## 4.3.2
- **The search window matches the Start menu (Windows 11).** Clicking Search on the taskbar, or typing in the Start menu, used to bring back the Windows look, because search is a separate Windows program. It now gets the same background, transparency, corners and text colour:
  - the list of results is a web page inside that window, so it gets its own style sheet. Watted does not read what you type or what it finds
  - results, tabs and the size of the window stay as in Windows
  - a switch under the background turns it off, and if search ever misbehaves with the style, it goes back to the Windows look on its own without touching the Start menu
- **Transparency in the Start menu works.** The blurred background was tied to the menu being the active window, which it never is: the search box owns that role, so Windows painted a solid colour instead. In battery saver, or with transparency effects turned off in Windows, the background stays solid
- **Watted's own tray and clock on every taskbar shape (Windows 11).** Until now only the Dock had them. Appearance > Tray and clock:
  - network, volume, battery and the clock take the place of the Windows ones. App icons stay where they were, menus included
  - extras to turn on: ping, network speed, the next event from your calendar, notifications
  - drag items on the preview to change their order, pull one off the bar to remove it. The real taskbar changes after you save
  - five clock layouts; seconds follow the Windows setting
  - ping goes to Cloudflare, Google, your router or an address of your own, once every five seconds. Nothing is measured while the tray is hidden, for example during a full-screen game, or when the screen is off
  - the background is rebuilt from the taskbar around it, so it also matches a transparent taskbar
- **Quick settings and calendar panels look like the volume bar** and open above the tray on every shape
- **Your calendar in the clock panel.** Connect Google, Outlook, iCloud or any other calendar with its private iCal address, or an .ics file:
  - dots under the days, a list of events for the chosen day, the next event on the taskbar, and dots in the calendar on the desktop
  - read-only and without signing in. Events go straight from the calendar to your PC and are kept in memory only. The address is encrypted with your Windows account and never goes into the log or into look profiles
  - repeating events with exceptions, all-day events and time zones are supported
- Dock tray options moved to the new page, together with the Watted icon. The clock and system icons are no longer items of the Watted widget, the tray has them now; if you used them there, the tray is turned on for you
- With only the tray on the taskbar, sensors are read less often

## 4.3.1
- **Start menu editor: options sit next to the preview**, so every change is visible while you make it. In a narrower window the list of sections folds to icons to leave room. The samples are now plain drawings instead of one of your apps
- **The Start menu changes only after you save.** Until then the layout lives in the preview. "Save and open" does both at once
- Colours in the preview change smoothly
- **Volume and brightness bar:**
  - hides sooner: after 1.5 s instead of 2 to 3, and less than a second after the cursor leaves it. The time can be changed
  - clicking anywhere else hides it at once; it stays while the cursor is on it
  - five animations to choose from: expand, slide, zoom, fade or none, each shown on its tile
  - a cursor that happened to be where the bar appears no longer keeps it on the screen
- **Changing the style or accent colour no longer stutters.** All colours are now swapped in one step, about four times faster in our measurements, and the window fades from one look to the other. Windows' own colours follow a moment later

## 4.3.0
- **Arrange the Start menu yourself (Windows 11).** Appearance > Start menu shows your desktop with your own pinned apps, and everything on it can be dragged:
  - move the search box, pinned apps, recommended items and the bottom bar to another place, or drop them outside the menu to hide them. Hidden parts wait below the preview
  - handles on the edges set the height, the width in columns, the rounding of the corners and the place on the screen: left, centre, right or the middle
  - a dashed frame shows where a part will land, the rest makes room while you drag, and every step can be undone
  - icon size, names, tiles behind the icons, background colour and transparency
  - five ready-made layouts to start from: Windows, Watted, Compact, Wide and Classic
- Changes reach the real Start menu at once, without restarting it. Closing Watted brings the Windows layout back
- The switch from 4.2.0 is gone. On newer Windows builds Watted looked for the menu's answer in the wrong folder, so the style turned itself off after a moment
- **The Windows volume and brightness bar stays hidden.** After Explorer restarted, or when Watted started before it, Windows blocked the message about it, so the original bar showed up under the one from Watted. The bar that Explorer shows on its own right after a restart is hidden too
- The taskbar shape also comes back by itself after Explorer restarts
- Windows' own Start menu options moved to the new page

## 4.2.0
- **Start menu in the Watted style (new, Windows 11).** Appearance > Explorer and Start > Watted style. Microsoft's own Start menu gets the look of the volume bar: one solid background, a thin border, larger corners, matching search box, categories, folders and right-click menus. It follows the chosen style, light or dark
  - No Windows files are changed. Windows itself loads a small Watted library into the Start menu process, through the same documented interface that Visual Studio uses to show the layout of an app. Turning the switch off or closing Watted brings the Windows look back
  - If the Start menu closes twice right after the change, or a Windows update renames its parts, the switch turns itself off and says why
  - When the look is on, Watted only waits for the Start menu process to end, nothing is checked in a loop
- **Choosing programs is easier to see.** Windows apps, Updates, Startup apps, Right-click menu, Privacy, Cleanup, the parts of a report and the widget's items are now tiles: the whole tile is clickable, a chosen one is highlighted and gets a drawn tick. Switches stay for single settings
- The keyboard of the laptop model fades out more slowly after it rises
- The installer's note about PawnIO only says what the driver is for

## 4.1.3
- **Volume bar follows the sound output.** After plugging in headphones or a monitor, Watted could keep changing the volume of the previous output, so the bar moved and nothing was heard. It now always controls the output Windows is using
- **Readings stay quick when one source is slow.** On a laptop left idle a reading took about 370 ms instead of 50. The battery and Bluetooth devices are now read on the side, so the processor and graphics no longer wait for them, and a graphics card or motherboard that answers slowly is asked less often. The battery is reopened after sleep
- **Less work in the background.** With the window minimized or in the tray, readings come every 2 to 10 seconds, depending on what is still visible (the taskbar widget, the icon by the clock). With the screen off or the computer locked: every 30 seconds, and the widgets rest. A window that is open but not active, for example on a second monitor, refreshes as before. Running tests and the power limit keep their pace
- Charts, statistics and the high-power alert take the longer gaps into account, and the chart shows a gap after sleep
- **Lighter turning of the model:** the laptop is redrawn two to three times less often while turning, and at most 60 times a second on 120 Hz and faster screens
- The log shows how long each sensor source takes
- Shorter hints and plainer error messages, unused code and texts removed

## 4.1.2
- **Smooth model animations.** Since 4.1.1 every frame drew the whole computer from scratch. The model is now built from ready-made layers: raising the keyboard, zooming, opening a panel and highlighting a part only move and fade them, so the window does about six times less work per frame in our measurements. Turning the model is lighter too
- The keyboard reacts sooner and rises a bit quicker, still starting and stopping gently
- The once-a-second refresh of the window waits until an animation ends, so it no longer drops frames in the middle
- **Plainer texts:** messages in the app, the installer and the uninstaller no longer talk about themselves ("I've unticked it"), they say what happens and what to do

## 4.1.1
- **PawnIO is now detected correctly.** Windows keeps the driver's service entry after it's uninstalled, so the installer showed "Already installed" and skipped it, and the uninstaller could report a failure that didn't happen. Watted, the installer and the uninstaller now check the entry in Apps, the same way the sensor library does. "Restart needed" is reported as such instead of an error
- **The keyboard rises calmly:** it starts and stops gently, tilts slightly like a lifted cover and only then fades out. It keeps its speed when you turn back halfway, so nothing jerks
- **Better-looking laptop:** raised keycaps with full legends, a real keyboard layout, bevelled edges, a trackpad, speaker holes and side ports. The parts now sit inside the case instead of lying on top of it, and cast shadows
- **Better-looking desktop:** a case with a frame and glass, square fans, a card with outputs and a vent that shows its heat, heatsinks and details on the motherboard. With liquid cooling the pump's display shows the processor temperature
- The mini PC got the same treatment, with ports on the front

## 4.1.0
- **No more freeze when opening Tests or Tools for the first time.** The window waited while Windows Defender scanned the new module file (almost 9 seconds in one log). Loading no longer blocks anything, and both pages are prepared in the background while you're not touching the mouse
- **Much less processor work after start:** .NET no longer recompiles thousands of its own methods in the first minute - about a third less processor time in our measurements
- **The laptop looks like a laptop:** the keyboard is in place and rises when you point at it, showing the parts underneath. In View choose On hover, Always or Never. With the keyboard closed the fans aren't drawn at all, so it's lighter too
- **New laptop interior with fixed places:** one or two fans with heat pipes, a separate graphics chip with its own memory, soldered memory chips or modules in slots (an empty slot is marked), up to three M.2 drives, a 2.5" drive and the battery. Parts are captioned with real values: capacity, charge, chip names
- **The laptop's screen says what the chart is:** name, current value and time range. Point at a part and the screen shows that part's chart instead
- Graphics cards in the desktop model have their names on them. And there's something hidden in the laptop

## 4.0.0
- **New first screen - your computer itself:** a 3D model put together from the parts Watted finds in this very PC, with live readings next to them. Drag to turn it, scroll to zoom, double-click to go back
  - Laptop, desktop or mini PC is recognized automatically, and so is what's inside: one or more processors, integrated graphics, up to four graphics cards, memory sticks (or soldered chips), every NVMe, SSD and hard drive, fans, battery, external drives and an external graphics card. More parts means a bigger board and case, so a workstation doesn't look like a small PC
  - The model shows real values: parts get warmer in color with temperature, the battery and memory are filled as much as they really are, a graphics card has its load bar, fans turn at their speed, and the laptop's screen shows the power chart
  - Click a part or its label for everything about it: temperature and power over the last minutes, load, clock speed, drive health with bad sectors, battery wear, every fan. Click the big number for the power chart, or the computer's name for Windows, displays and network
- **View (new):** on a desktop choose the case (Classic, Fish tank, Compact, Open frame), air or liquid cooling and where the radiator is - Windows can't tell that. Watted asks once, next to the model, and the question waits while you use other pages. "Plain list" replaces the model with an ordinary specification with live readings
- Light on the PC: the model is drawn only when something changes (under 1 ms), only the fan blades move, and they stop when the window isn't active, after 40 seconds without the mouse and without a graphics card. Nothing is drawn in the background
- The four tabs of the old Overview (Live, Hardware health, Specifications, Event log) are gone - everything from them is under the part it belongs to

## 3.9.2
- **Volume and brightness bar sits higher:** with an automatically hidden taskbar it now leaves room for it, so the taskbar no longer covers the bar when it slides in
- Fixed: switching the bar between the bottom and the top of the screen did nothing while the bar was visible

## 3.9.1
- **Appearance and Widgets are now one page:** Style, then Desktop (widgets, volume and brightness, in-game overlay), Taskbar (shape and layout, Watted widget, next to the clock) and Windows (colors, Explorer and Start). Each section is built only when you open it, and one Save / Revert bar covers all of them
- **Brightness bar in the Watted style:** the laptop's brightness keys now show the Watted bar instead of the Windows one. Other Windows indicators, such as airplane mode, stay as they are
- **Color of the volume and brightness bar** right next to its other options: same as Watted, one of the ready colors, the Windows accent, or taken from the cover of the song that's playing. Every change shows up on the real bar right away
- **New animations of the bar:** it slides in as a small pill and opens up, and closes the other way round; while music plays, the level turns into a wave that moves with the sound; the title and cover change with a transition; pressing a key at the very end of the scale gives a little bounce. Nothing is drawn or checked while the bar is hidden, and all of it follows the "Animations" setting

## 3.9.0
- **Choose a style for everything:** Orange (dark orange and black, the default), Graphite, Navy, Forest and Light. One choice covers Watted, its widgets, the splash screen and the uninstaller; the installer follows it too. The first start shows a short screen to pick it. "Apply to Windows too" sets the same light / dark mode and accent color in Windows, and turning it off brings the previous ones back
- **Desktop widgets (new):** clock, calendar, weather and hardware, placed on the desktop under every window. Drag them anywhere (they snap to edges and to each other), change size and background, lock the position. They don't refresh while a window covers them, in full-screen games or when the screen is locked
  - Weather: type a city or use "Detect" - nothing is looked up until you choose. Coordinates are rounded to about 10 km
- **Volume bar in the Watted style (new):** replaces the Windows one when you press the volume keys, with the song that's playing and its controls
- **Tools, sorted by what they do:** Windows, Files, Programs, Internet - a list on the side, one tool at a time. New ones:
  - Startup programs: what opens with Windows and how much it slows the start down (measured by Windows), with a switch for each. The same switch as in Task Manager
  - Right-click menu: hide items that programs and Windows add to it; the programs themselves stay
  - Duplicate files: compares contents, not just names, always keeps one copy and moves the rest to the Recycle Bin
  - Program updates: a list from winget (built into Windows), one at a time or all together, without installer windows
- **The same side list on every page** with more than one section (Tests, Tools, Appearance, Widgets, Settings) instead of tab bars and unfolding tiles. In a narrow window it shrinks to icons
- **Less memory in the background:** 15 seconds after the window is hidden, its pages, charts and module views are released and come back with the same state when you open it. The log shows memory before and after
- Clearer light style, no all-caps labels, empty status lines no longer take up space
- Fixed: the log showed hours-long sensor reads after the PC woke up from sleep

## 3.8.5
- **No more freezing when you open Tests or Tools:** the module loads in the background and its page shows up right away with a loading bar; every section (tab) is built only the first time you open it; drive, network-adapter and Wi-Fi lists are read in the background, so a sleeping hard drive or a card reader no longer stops the window; the modules are compiled ahead of time (ReadyToRun) just like Watted.exe. Also fixed an error thrown when the "running" dot appeared on a tab. The log records how long a module took to load and build its page
- **Tools on one page in two groups:** Windows (Cleanup, Disk space, Apps, Privacy) and Internet (Speed and ping, DNS, Connection). Every tool is a tile like in the installer - icon, name and its current state ("2.4 GB can be removed", last speed result, current DNS) - that unfolds in place with an animation; opening one folds the previous one
  - Cleanup: one button that goes "Analyze" → "Clean up", file preview under "Show files"
  - Disk space: drive choice only when there's more than one, size bars grow in, the largest files as a list
  - Speed and ping in one tile: the connection test and, right below it, live ping to the router or any address
  - DNS: servers as a list with a check mark and the measured response time
  - Connection (new): every active adapter with link speed, IPv4 / IPv6, gateway, DNS servers and MAC (selectable), plus Wi-Fi details
- **Internet speed test (new):** ping and jitter, then 10 s of download over 6 connections and 8 s of upload over 4, against the nearest Cloudflare server (the same one speed.cloudflare.com uses). Live values and a chart while measuring, the server's city, and the last 8 results kept. The result is the average after the connections have warmed up, so a slow start doesn't lower it
- **Settings on one page:** the same unfolding tiles in three groups instead of tabs - pick what you want to change and it opens in place, with the option on the left and its control on the right
- **Nothing pops in any more:** status messages, results, warnings, notification thresholds, extra options and banners unfold to their height and push the rest of the page smoothly; the marker on every tab bar slides to the chosen tab; cards enter a little slower and softer, like in the installer. Animations run only at the moment of change and follow the "Animations" setting
- **Overview:** the power draw sits inside a ring that shows how it splits between components
- **No more glows and gradients** in the installer, the uninstaller, the splash screen and behind buttons - plain colors instead
- Everything new is translated (Polish / English)

- **Lighter on the PC (the most important part of this version):**
  - Faster start: sensors start while the window is still being built, the slow Windows counters (power, clock, ACPI temperature) are prepared in the background instead of holding up the first reading for seconds, and the specs card is read only after the window appears
  - Pages are built only when you first open them (Power, Personalization, Widget, Statistics, Settings) - less memory and a shorter start; modules load the first time their tab is opened
  - Program code is compiled ahead of time (ReadyToRun), so the processor doesn't compile hundreds of methods at start and when pages open; the .NET memory manager keeps less spare memory
  - Hidden in the tray or minimized: after 15 seconds Watted gives back memory it doesn't need while the window is hidden
  - The pulsing "test running" dot no longer keeps the window redrawing 60 times a second while it's hidden
  - The log records how long each stage of the start took (to find what slows it down on a given PC)
- **Installer that only moves forward:** Start → modules → last settings → installation → done, with a step bar at the top. Short labels with an (i) bubble that explains each item instead of walls of text. Only the modules you pick are highlighted (unselected tiles stay grey, the focus outline appears only when using the keyboard). After "Start Watted" a loading bar stays until Watted shows its window (the very first start of a new version takes longer while Windows checks it), and the installer no longer freezes at that moment
- **Calmer home page:** at the top just how much the PC draws now (big number) and which computer it is; the rest is split into views - Live (components, battery, chart), Hardware health (drives, fans and motherboard, Bluetooth devices), Specifications and the event log (expert mode) - instead of one long column of cards. Component notes moved into (i) bubbles
- **Drive health with bad sectors:** SATA and HDD drives now show bad sectors (reallocated + pending + unreadable, with the breakdown on hover), uncorrectable errors and transfer (cable) errors read straight from SMART; any attribute below the maker's threshold marks the drive as failing. NVMe drives show media errors, spare cells and unsafe shutdowns. The hardware report includes bad sectors too
- **Tests → Processor → Each core separately:** the same calculations pinned to every physical core in turn, with every result checked against a reference. Shows a core that makes calculation errors (typical of too aggressive undervolting / Curve Optimizer) or is clearly slower than the rest; P- and E-cores of hybrid processors are compared separately. 2 s, 10 s or 1 min per core
- **Side menu in groups** (readings | Windows and power | tests and tools) with one selection marker that slides to the chosen page; pages slide in from below or above depending on where they are in the menu. The accent glow behind the page title is gone
- **Cleaner, easier to read:** higher contrast (cards stand out from the background without outlines, brighter secondary text, slightly larger small print), no page subtitles, and explanations moved into (i) bubbles instead of extra lines of text
- **No more expert mode:** the Simple / Expert switch, the badge, the accent line and outlines are gone. The advanced tools (CPU watt limit, minimum performance and EPP, Windows power plans, app rules, event log) are under Settings → Advanced → "Show advanced options". The chart on the Overview no longer depends on it
- **Tests:** instead of tightly packed tiles, a tab bar with an icon and name per section (a dot shows where something is running); section headers without repeated icons and fixed descriptions, more space between result tiles
- **Clearer names:** Overview, Power, Appearance, Widgets; in Tests "Memory" and "Drives", "Bluetooth devices" on the Overview
- **Widgets page split into views:** On the taskbar / Next to the clock / Overlay - one thing at a time instead of six cards in a row
- Views on Appearance, Settings and Statistics use the same quiet tab bar, and section titles are normal headings instead of small accent-colored capitals
- Settings → Notifications: a threshold slider shows up only for notifications that are turned on (and the list only when notifications are on); option tiles inside cards no longer have a second border
- **New uninstaller in the Watted style** (dark / light, the app's accent): switches for what else to clean up with (i) bubbles, a loading bar while removing (the window stays responsive) and a finish screen. At the end you can - but don't have to - say what Watted should do better: pick reasons, write a few words and open GitHub with the text ready (nothing is sent automatically, "Close" always works)
- **Smoother interface, like the installer:** switches slide and fade into the accent color, buttons, chips, option cards and menu items fade their highlight, selected tiles show a check mark that pops in, big buttons give a little when pressed. All of it runs only at the moment of change and follows the "Animations" setting
- Long explanations for the power limit and the widget preview moved into (i) bubbles

## 3.5.0
- **Modules and a new installer of our own.** Tests and Tools are optional modules. The new installer looks like Watted (dark / light like Windows) with smooth transitions: a short intro, big tiles to pick what to install, a progress ring with steps and a finish screen. It works offline - every module is inside it - and starts instantly (small, uses the .NET Framework built into Windows; files compressed with LZMS built into Windows). Dependencies are checked: Tests need the PawnIO driver, so ticking Tests adds it and unticking PawnIO unticks Tests; a driver that is already installed isn't installed again. Files are unpacked next to the app, checked with SHA-256 and only then swapped - if anything fails, the previous version stays untouched. An update keeps one entry in "Installed apps", the same folder, modules downloaded in Watted and the desktop shortcut; the installer also offers repair, changing modules and uninstalling. Tabs of modules you didn't install stay in the menu and offer a one-click download (checked against the release's SHA-256) - downloading Tests also installs PawnIO when it's missing. Modules can be added or removed later in Settings → Advanced → Modules
- **In-app updates:** "Install" downloads the new installer from GitHub (size and SHA-256 checked), closes Watted, installs the update with the same modules and starts Watted again. Modules downloaded in Watted are updated together with the program (the update shows only a small progress window), and the portable version only links to the release page (so no second copy lands in Program Files)
- **Home page:** new "Fans and motherboard" card (fan speeds with their control setting, motherboard and graphics card fans, motherboard temperatures) and "Drives" card with SMART health: good / warning / bad, temperature, life left, data written and power-on hours (NVMe health log included). Drive models moved from the specs card to the new card; specs keep the disk space per partition
- **New notifications:** a fan stopped spinning, drive health got worse, high drive temperature and low disk space (alongside the existing temperature and power ones). Fans stopped on purpose (semi-passive mode, control near 0%) don't count as a failure
- **Look profiles:** save the current look (Watted, taskbar, widget, dock, overlay, Start icon) under a name, switch with one click, export to a file and import someone else's
- **FPS counter in the overlay:** frames per second of the game in front (DirectX 9-12), counted from Windows events without touching the game
- **Tests** (module), now in two groups - performance and hardware:
  - Stability test: processor, AVX, cache, RAM and graphics card, from 1 minute to no limit. Every calculation result is verified (hardware errors are detected, not just crashes), with live temperature / power / clock charts, a throttling indicator and an automatic stop at a chosen temperature
  - Processor: compression, AES, SHA-256, FP64 and integer speed on one core and on all of them, plus how many times faster all cores are than one
  - RAM: read, write, copy and latency, compared with the theoretical bandwidth of DDR4 / DDR5 and of your own memory
  - Graphics: FP32, FP64 and memory bandwidth through DirectX 11 compute, shown as a percentage of your card's specification and next to similar cards (manufacturer data). Runs in a separate process, so a driver error can't close Watted
  - Disk: like CrystalDiskMark (SEQ1M Q8T1, SEQ1M Q1T1, RND4K Q32T1, RND4K Q1T1), bypassing the Windows cache, with the drive model and type detected automatically and a comparison with typical HDD, SATA and NVMe drives; the test file is always deleted
  - Monitor: full-screen patterns on the chosen screen - solid colors for dead and stuck pixels, uniformity, gradients, black and white steps, sharpness and a motion test with animation smoothness
  - Keyboard and mouse: every key lights up on a full keyboard layout (Win and Print Screen included), most keys at once, mouse buttons, wheel, double clicks and the mouse polling rate
  - Sound: left / right / both channels and a 20 Hz - 20 kHz sweep, choosing the output; microphone level live, 5-second recording and playback
  - Battery: real battery life measured at your current use (average drain and how long a full battery lasts; laptops that don't report power draw get the estimate from the charge drop), plus the Windows battery report
  - Hardware report: specs, sensors, drives, battery and test results in one HTML or PDF file, or as text to paste
  - Results in standard units instead of points, each with the change since your previous test; big tiles with icons and calm animations that follow the "Animations" setting
  - Tests on hybrid processors (P- and E-cores) run at full speed, so single-core results are repeatable
- **Tools** (module, Ctrl+7):
  - Cleanup with a preview: temporary files, Windows update downloads, Delivery Optimization, error reports, memory dumps, shader caches, browser caches and the Recycle Bin - you see the size and the largest files first; files in use and anything outside these folders are never touched
  - Disk space analyzer: which folders take the most (click to go deeper) and the largest files, read-only. OneDrive files kept on the device are counted, online-only ones aren't (they take no space)
  - Privacy: 16 switches for ads, suggestions, web results in search, activity history, typing data, Recall, Copilot and diagnostic data. Watted keeps the previous values - turning a switch off restores exactly what was there, and "Undo all" reverts everything
  - Preinstalled apps: remove Windows extras (news, weather, games, partner apps…) with system parts protected (including the Windows language pack, Edge, OneDrive and Quick Assist); every removed app can be reinstalled from the Store with one click
  - Network: DNS servers (Cloudflare, Google, Quad9, AdGuard, OpenDNS or automatic) with a speed test, ping with a live chart, jitter and packet loss, and Wi-Fi details (signal in dBm, band and channel, Wi-Fi standard, link speed)
- Processor clock speed is now read from Windows when the driver can't provide it, and an approximate temperature from the ACPI sensor; when the exact temperature is missing, Watted says why and offers to install PawnIO
- The old CPU stress test on the Power page was replaced by the new stability test
- Sensors now also read processor and graphics card clock speeds

## 3.3.0
- Animated splash screen while Watted starts (logo, glow, progress and what is happening); it doesn't appear when Watted starts with Windows and can be turned off
- Smoother interface: the window fades in, cards on every page slide in one after another, the side-menu marker animates and a short message confirms "Changes saved" / "Previous settings restored"
- Dark mode on a schedule: Watted switches Windows to dark mode at a chosen time and back to light (a manual change stays until the next switch)
- Dock quick settings: dark mode and power mode tiles
- New Windows options: snap layouts on the maximize button and shaking a window to minimize the others
- Installer: follows the Windows light / dark setting and has new artwork for every display scaling, plus clearer welcome and finish pages

## 3.2.1
- Dock clock: time and date on one line (the default; the date under the time is still available)
- Personalization and Widget pages: every change brings up the "unsaved changes" bar (Save / Revert), not only the taskbar shape. Leaving the page or closing the window with unsaved changes asks whether to save them; "No" restores the settings from before the changes
- Watted closes cleanly when Windows shuts down or signs out

## 3.2.0
- Dock: no more empty space next to the clock - the clock (or the system icons) fills its side of the dock, and spots with nothing on them are no longer clickable (they used to open Watted)
- Dock tray options in Personalization: which icons show (hidden-icons arrow, network, volume, battery), battery percentage next to the icon and the clock's second line (date, weekday or time only)
- Dock quick settings: Wi-Fi networks (connect, with a password for new networks, disconnect, Wi-Fi on/off), Bluetooth (on/off, paired devices, connecting and disconnecting headphones and speakers) and choosing the sound output; the battery row lights up only when the pointer is on it
- The dock keeps up better with an auto-hiding taskbar: the taskbar color is read in the background with a single screen read, and the dock layout is kept while the taskbar is hidden

## 3.1.0
- Island and dock with the widget, every combination: "Next to the icons" (inside the island / dock; items spread over both sides automatically so everything stays centered with no empty space, or sides set by hand), new "Separate island" (a small island right next to the island / dock), "Next to the clock", "Left edge" and "Center". In the dock "Next to the clock" is the same as "Next to the icons"
- The island no longer jumps or blinks when numbers change: widths only grow at once and shrink after a few seconds
- Same color as the taskbar: the Watted parts of the island / dock are transparent over the real taskbar; only while the Start menu or a Windows panel is open do they get their own background (measured under them) - the clock stays visible with the Start menu open
- With the taskbar icons aligned left, the dock puts everything on the right (there is no room on the left)
- New option: solid taskbar color (no Windows transparency) for a fully uniform island and dock
- Darker dock panels (calendar, quick settings)
- Expert mode looks different: accent line at the top, tinted side menu, accent outline on cards and a dot on the logo
- Computed settings are no longer written to settings.json

## 3.0.10
- Island and dock work again when Windows doesn't expose the taskbar icons through UI Automation (seen after a Windows update): Watted searches the raw automation tree and other Explorer windows, and if that fails it finds the icons in the taskbar image itself
- Calmer layout: long descriptions under settings moved into small "i" circles (hover or click to read)
- Personalization: a bar with "Apply to the taskbar" appears at the bottom of the window whenever the taskbar preview has unsaved changes - no scrolling to save

## 3.0.9
- Dock: the clock and system icons show up together with an auto-hiding taskbar - a maximized window is no longer mistaken for a full-screen game (that hid the dock's clock and brought it back with a delay); after a real full-screen app they come back with a short fade
- Dock panels open with a gentle zoom from the dock and never overlap the taskbar, also when they grow (brightness slider)
- The ^ arrow in the dock opens the Windows hidden-icons list right above the arrow instead of in the screen corner

## 3.0.8
- Dock layout "Centered as a whole" (default): the arrow and system icons on the left of the app icons, the clock on the right - the whole dock is exactly in the middle of the screen. Windows doesn't let other apps move its taskbar or its icons (moving the window from 3.0.7 is removed); "Everything on the right" keeps the previous layout
- Dock: the Watted parts sit in a cut-out of the taskbar shape with their own background in the taskbar's color, so the clock stays visible when the Start menu is open and never overlaps the app icons
- Dock panels: the panel keeps the taskbar active, so an auto-hiding taskbar stays shown while the calendar or quick settings are open; the panel no longer slides over the dock when it grows, and closes on a click anywhere else

## 3.0.7
- Dock: clicking the clock opens a Watted calendar right above the dock (time, date, month view, buttons for notifications and date settings); clicking the system icons opens Watted quick settings above the dock (connection, volume, screen brightness, battery, link to full Windows quick settings). Can be switched back to the Windows panels in Personalization

## 3.0.6
- New "Dock" taskbar shape: the icon island with the clock, network / volume / battery and the hidden-icons arrow right next to the icons; everything is clickable like the Windows tray (clock - calendar, icons - quick settings, arrow - hidden icons, mouse wheel - volume)
- Island with the clock hidden: a widget placed "next to the clock" no longer uncovers the hidden clock - it gets its own island in the taskbar's color
- Integrated graphics (e.g. Intel Core Ultra): power is taken from the processor's graphics sensor or the Windows energy counters when the graphics driver doesn't report it

## 3.0.5
- Taskbar shape is chosen on a live preview (your own wallpaper and the taskbar in the chosen shape) and goes to the real taskbar only after "Apply to the taskbar"
- Island: when the icons can't be measured for a moment, Watted retries instead of briefly showing the rounded floating bar
- The "Dock" shape was removed; a taskbar left narrowed by 3.0.3-3.0.4 is restored to full width when Watted starts (and when uninstalling)
- Leftover taskbar shapes from a previous run are cleaned up at start

## 3.0.4
- Dock: icons and the Windows clock sit right next to each other in one compact island in the middle of the screen (the empty space of the narrowed taskbar is cut off, and the island is re-centred after every change)
- The Watted widget on an island or dock gets the real taskbar background under it: attached to the clock (one shared island) or as its own small island on the left or in the middle – no more numbers floating on the wallpaper
- New widget position "In the middle" (when the Windows icons are aligned to the left)

## 3.0.3
- New taskbar shape **Dock**: the whole real taskbar (with the Windows clock and tray) narrowed to the middle of the screen; it grows when new apps open. Watted checks whether Windows accepts the narrower taskbar and falls back to the floating shape if not
- **Island** stays an island: an oval around the icons, with the clock as a separate island or hidden
- The widget is never turned on by itself – only on the Widget page. "Next to the icons" puts it on both sides of the app icons with the Island or Dock shape; the clock and network / volume / battery icons are items you add yourself
- The Windows tray is never replaced by Watted's own icons

## 3.0.2
Dock (new)
- "In the island" widget mode: one centered oval with Watted values on the left, app icons in the middle and a clock with network / volume / battery on the right – like a dock. The Windows tray is hidden; clicking the clock opens the calendar and notifications, clicking the icons opens Quick Settings, the mouse wheel over them changes the volume
- Every widget item can go to the left or right side of the island

Widget page
- Rebuilt: where to show the widget (in the island, next to the clock, on the left, off) with pictures, a live preview drawn exactly like the real widget, and separate cards for items, look and behavior
- New items: clock with date, and network / volume / battery icons

Taskbar
- Widgets and the Start icon move together with an auto-hiding taskbar at the same moment (moved from a dedicated event thread) and stay on top of it – no delay when the taskbar slides in
- Uninstalling restarts Explorer, so nothing changed by Watted is left on the taskbar or in the Start menu

## 3.0.1
Personalization
- Own Start button icon: Watted, grid, ring, spark, hexagon, orbit, a letter or your own image; background like the taskbar, accent, dark or light. Clicking and the Start menu work as usual
- Island taskbar: the icon island is symmetric around the middle of the screen, and the clock / tray is either a separate island on the right or hidden completely
- Auto-hiding taskbar: it slides in already as an island / floating bar (no flash of the regular taskbar), and the shape follows it instantly
- Taskbar icons are measured more reliably (tray items and wide containers no longer stretch the island)
- Switches on the Personalization page react instantly – Windows is notified in the background instead of freezing the window for a moment
- Settings that Windows shows only after an Explorer refresh say so, with a "Restart Explorer" button

## 3.0.0
A new look and a lot more than power readings – Watted is now also a tool for making Windows look the way you like.

New design
- Side menu instead of tabs: Home, Power modes, Personalization, Widget & overlay, Statistics, Settings (can shrink to icons)
- Mica / Acrylic window background on Windows 11, page header with the current total power, calmer cards and spacing
- Settings is a full page instead of a pop-up window

Home page
- Your computer at a glance: model, Windows version, processor, graphics, memory and storage, uptime and memory in use
- Specs: RAM (type, speed, modules / slots), drives with free space, displays (resolution, refresh rate, scaling), motherboard and BIOS, network
- Component cards show cores / threads / base clock / cache for the CPU and memory / driver for graphics cards

Personalization (new)
- Taskbar shape: standard, floating (rounded with a gap) or island (an oval just around the icons, like the Ubuntu dock) with the tray as a separate island; roundness and gap, all monitors. It reshapes the real taskbar – nothing is injected into Explorer, and it goes back to normal when Watted closes
- Taskbar layout: alignment, search, Task View, Widgets, auto-hide, seconds in the clock, badges, "End task", button combining, taskbar on all displays
- Colors and background: light / dark Windows and apps, transparency, accent on taskbar / title bars, animations, wallpaper and fit, desktop icons
- Explorer and Start: classic right-click menu, file extensions, hidden files, compact view, where Explorer opens, Start layout, recent files, tips
- Every original value is saved before a change – one click restores everything (also offered by the uninstaller)
- Watted's own look: window background, corners, spacing, interface size, narrow side menu, page animations, start page

Fixes
- CPU card showing no data on some laptops: when the sensor library can't read the processor, Watted now uses Windows' own counters (power from "Energy Meter", load, ACPI temperature) – no driver needed
- Diagnostic info now includes the detected CPU / GPU sensors and the last lines of the log
- Yesterday's summary notification could fail to show (wrong text format)

Removed
- Energy and cost card, cost and CO₂ in statistics
- Sensors and Processes tabs (the useful parts moved to the Home page)

Also since 1.9.2 (previously unreleased 2.0.0 and 1.9.3 – 1.10.0)
- Power modes: screen brightness slider and quick actions (turn off screen, lock, sleep, hibernate)
- App rules (expert): a program starts → a chosen power mode, it closes → the previous mode comes back
- CPU stress test (expert): 30 s / 1 min / 3 min, max and average watts, max temperature, safety stop at 100 °C
- On-screen overlay with power, temperature, load and battery – draggable, lockable (click-through), adjustable size and opacity
- Tray menu: power modes, widget and overlay on/off, quick actions
- System-wide shortcuts: Ctrl+Alt+W (show/hide), Ctrl+Alt+O (overlay), Ctrl+Alt+P (next power mode); Ctrl+1…5 switches pages in the window
- Accent colour (7 colours or the Windows accent)
- Advanced settings: shortcuts, update check, settings export / import / reset, diagnostic info
- Update check against GitHub releases with a banner and a notification (can be turned off)
- New notifications: charger plugged in / unplugged, yesterday's summary, new version
- Event log of the session (expert): mode changes, app rules, charger, sleep and resume, notifications
- Much lower memory use over long sessions: the sensor library's per-sensor value history is turned off
- "Tray icon always visible" no longer hides the icon when the widget is off
- New "Taskbar" tab next to Live / Power modes / Statistics – the widget and tray icon options moved out of Settings; Settings keeps the general options, notifications and history
- Uninstaller asks what to remove: settings and history, power plans added in Watted and (optionally) the PawnIO driver – nothing is left behind if you tick everything; the CPU power limit is reverted first
- Taskbar widget slides in and out together with an auto-hiding taskbar instead of popping in and out
- Taskbar widget: even spacing between the battery label and the percentage (the charging bolt now has its own slot)
- Taskbar widget: nicer look – drawn separators, softer smaller labels, rounded tile with a subtle border
- Fixed Explorer (taskbar and desktop) briefly crashing when the app was closed: the widget window is no longer attached to the taskbar window; it is kept on top by re-raising it right after the Start menu / taskbar takes focus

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
