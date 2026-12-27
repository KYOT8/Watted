# Privacy

[Back to the project page](../README.md) · [Polski](privacy.pl.md)

Watted doesn't collect or send any data and has no telemetry. It connects to the internet only to ask GitHub
for the latest release (every few hours, can be turned off in *Settings → Watted updates*; nothing about your computer
is sent), when you click "Install automatically" for the PawnIO driver, "Download module" or "Install" for an update
(files from the GitHub release, checked with SHA-256), and when you start a ping, a DNS speed test or an internet speed test in Tools (the speed test uses Cloudflare's speed.cloudflare.com servers).
The weather widget asks [Open-Meteo](https://open-meteo.com) for the forecast only after you type a city or click "Detect"; the coordinates are rounded to about 10 km.
The optional ping on the taskbar sends one packet every five seconds to the address you choose. Calendars you connect are read straight from their own server; their addresses are stored encrypted with your Windows account, and events are never written to disk.
Program updates use Windows' own winget. Settings and statistics stay on your
disk in `%AppData%\Watted`.
