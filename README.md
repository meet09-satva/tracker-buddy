# Tracker Buddy

A small always-on-top widget for **Satva Time Tracker**: time worked today, when your 8:30 completes,
idle time, weekly and (optional) monthly hours, and a warning before the tracker's idle auto-stop.

It only **reads**: it never changes Time Tracker's data or anything on OM.

## What it reads

- **Time Tracker on your PC**: its local database and session file, for your worked time.
- **OM (om.satvasolutions.com)**: your own leave, flexi leave and the company holidays, at start and every 6 hours (on by
  default; switch it off in Settings → Leave and holidays from OM). If you turn on **Portal manual logs**, also the
  time you entered on the portal, every 30 minutes.
- To read OM, Buddy uses the login token that Time Tracker already saved on your PC. It sends the token only to OM and
  never saves its own copy.
- **GitHub**: checks for a new version at start and every 6 hours.

Your settings, daily totals and leave dates are saved only on your PC, in `%LOCALAPPDATA%\TrackerBuddy`.

## Install

1. Download **`TrackerBuddyApp-win-Setup.exe`** from the [latest release](https://github.com/meet09-satva/tracker-buddy/releases/latest).
2. Run it. If Windows shows *"Windows protected your PC"*, click **More info → Run anyway** (the app isn't code-signed).
3. The widget opens and a **Tracker Buddy** shortcut is added to your Desktop and Start menu.

Updates install automatically (checked at start and every 6 hours). Right-click the widget → **Check for updates** to check now.

## Use

- **Hover** the pill to see the full card; **drag** it anywhere.
- **Gear** icon → Settings: this week's required hours, default weekly hours, daily target, this month's goal, shortcut, alerts.
  An orange line under **Daily target** means five days don't add up to your default week, so check both numbers.
- **Monthly goal**: set automatically on the 1st of every month to that month's Mon–Fri days × your daily target.
  Holidays, leave, half days and flexi leave lower it. Dedicated developers can set their own hours in Settings; they
  count for that month only, so set them again each month. **Auto** in Settings goes back to the automatic number.
  Turn on **Monthly bar** to see it on hover (off by default).
- **Calendar** icon → Week, Month and Projects views. The month total shows **C** (your current hours/day) and
  **R** (hours/day needed on the remaining weekdays to reach the monthly target).
- **Catch up** (on hover, only when you're behind): the hours to reach today so the week completes by Friday.
  Your leave and the company holidays are read from OM and counted.
- **Break reminder**: after 90 minutes of non-stop work the pill suggests a 5-minute break, once more 30 minutes later.
  No sound. Change it to 60 or 120 minutes, or turn it off, in Settings.
- **Water reminder** (off by default): "Time for some water" every 30 minutes of tracked time, with an aqua rim.
  No sound. Turn it on in Settings.
- **Ctrl+Alt+B** shows / hides the widget (changeable in Settings).
- Uninstall from Windows **Settings → Apps**.

## Release a new version (maintainer)

```powershell
./release.ps1 1.0.1
```

Builds, runs the self-test, packs with [Velopack](https://docs.velopack.io) and publishes a GitHub release.
Needs the .NET 10 SDK, `dotnet tool install -g vpk`, and `gh auth login`.
