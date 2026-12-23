# ConnectionMonitor

<img src="src/ConnectionMonitor.App/Assets/app-256.png" alt="" width="96">

A Windows program that keeps an eye on your Internet connection and helps you understand **where the problem starts** when something goes wrong: in your home router, in your provider's network or on the Internet.

## Download

**[Download the latest version](https://github.com/lcrd42/ConnectionMonitor/releases/latest)**: get the `ConnectionMonitor-Setup-….exe` file.

1. Open the file and accept the administrator prompt.
2. Start ConnectionMonitor from the Start menu.

It needs 64-bit Windows 10 or 11. There is nothing else to install.

The setup is not digitally signed, so Windows may show the "Windows protected your PC" warning: to continue, choose *More info*, then *Run anyway*.

To update the program, open the latest setup. To remove it, use Windows Settings, as with any other app.

## What it does

- **Overview**: connection status, latency, jitter and packet loss towards the router, the provider and the Internet, with a chart over time and the list of outages.
- **Hourly map**: the hours when the connection is at its worst.
- **Traffic**: how much each program downloads and uploads.
- **Load test**: checks whether the line slows down when it is full, for example during a download (bufferbloat).
- **Report**: a summary of today, the last 7 days or the last 30 days.

The app is available in English and Italian, with a light and a dark theme.

## How it works

The app shows the data; a Windows service collects it, and runs only while the app is open. Every 2 seconds it measures the response of the router, the provider and a few public servers (Cloudflare, Google, Quad9).

## Privacy

Measurements and history stay on your PC, in `C:\ProgramData\ConnectionMonitor`, readable only by administrators. The program contacts only the servers it uses for its measurements and sends no statistics to anyone.

Reports contain addresses from your network: read them before you share them.

Uninstalling the program keeps the history: to remove it, delete that folder.

## If a game reports problems

Traffic per program reads Windows network events, and some anti-cheat systems may not like that. If a game disconnects you, try closing ConnectionMonitor while you play.

## Building from source

You need the .NET 10 SDK or later.

```
dotnet build ConnectionMonitor.slnx
dotnet test --solution ConnectionMonitor.slnx
```
