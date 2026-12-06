# Monitor Dimmer

[Deutsche Fassung](README.md) · **English**

Automatically dims your secondary monitors while you play and restores them afterwards.
Runs quietly in the notification area of the taskbar, in the Windows 11 design (light and dark, with the Windows accent color).

As soon as a game from the game list runs in the foreground, Monitor Dimmer applies the matching profile: brightness and contrast of each monitor are set via DDC/CI, and optionally actions run as well (e.g. closing programs, switching the power plan or the audio device). When the game ends, everything is restored.

Redevelopment of Monitor Dimmer 1.3 from 2017; its configuration format is still read.

| Light | Dark |
|---|---|
| ![Tray menu, light](Screenshots/hell.png) | ![Tray menu, dark](Screenshots/dunkel.png) |

<details>
<summary>More screenshots</summary>

| Light | Dark |
|---|---|
| ![Game list, light](Screenshots/spieleliste-hell.png) | ![Game list, dark](Screenshots/spieleliste-dunkel.png) |
| ![Actions, light](Screenshots/aktionen-hell.png) | ![Actions, dark](Screenshots/aktionen-dunkel.png) |
| ![Schedule, light](Screenshots/zeitplan-hell.png) | ![Schedule, dark](Screenshots/zeitplan-dunkel.png) |
| ![Shortcuts, light](Screenshots/tastenkuerzel-hell.png) | ![Shortcuts, dark](Screenshots/tastenkuerzel-dunkel.png) |
| ![Monitors, light](Screenshots/monitore-hell.png) | ![Monitors, dark](Screenshots/monitore-dunkel.png) |
| ![General, light](Screenshots/allgemein-hell.png) | ![General, dark](Screenshots/allgemein-dunkel.png) |
| ![About, light](Screenshots/info-hell.png) | ![About, dark](Screenshots/info-dunkel.png) |

The screenshots show made-up sample data and the German user interface. They are created automatically when building (`"Monitor Dimmer.exe" --screenshots`).
</details>

## Features

- **Profiles** – brightness and contrast for each monitor per profile, e.g. "all dimmed", "right monitor brighter", "VR"
- **Automatic mode** – detects the game in the foreground; a short Alt+Tab or overlays do not undim right away (adjustable delay)
- **Schedule** – dims at fixed times while idle, e.g. in the evening from 20:00 to 07:00
- **Smooth transition** – the brightness changes in several steps instead of jumping (can be switched off on the "General" page)
- **Game list** – games per profile with icon and status, search box, wildcards `*` and `?`, search for new and missing games, add the game in the foreground via the menu or a shortcut
- **Actions** – when a profile is activated and deactivated: stop and restart programs, stop and start services, power plan, default audio device, scheduled tasks, commands; check for missing programs
- **Shortcuts** – global, freely assignable (pause, automatic mode, enforce profile, reapply …)
- **Monitors** – graphical overview with arrangement and current values; each monitor keeps its number even if Windows changes the order or a monitor is missing; notification when a monitor does not respond
- **One window** – Monitors, Game list, Actions, Schedule, Shortcuts and General (settings) as pages with navigation (click the tray icon); Save and Cancel apply to all pages together, with a prompt for unsaved changes; the window remembers its size and screen
- **Safety** – the monitors are undimmed on exit, sign-out and after crashes; the configuration is backed up with versions before every save
- **Autostart** – with administrator rights via the Task Scheduler, without a UAC prompt at every sign-in; only from a protected folder (e.g. under "Program Files"). Actions such as "Stop service" only run with administrator rights if they were saved (confirmed) in Monitor Dimmer; Monitor Dimmer always opens programs and web pages without administrator rights
- **Language** – user interface, messages and manual in German and English; automatic by the Windows display language or fixed on the "General" page > Language
- **Updates** – checks Releases for a new version shortly after every start; installation with one click in the tray menu (the configuration is kept, can be switched off on the "General" page). Only signed updates are installed (`Monitor-Dimmer-<version>.manifest` in the release)

## Installation

1. Under [Releases](../../releases), download the latest `Monitor-Dimmer-<version>.zip`.
2. Extract `Monitor Dimmer.exe` (and `Liesmich.txt`, `Readme.txt`) into a folder of its own, e.g. `C:\Program Files\Monitor Dimmer` (protected folder, required for autostart with administrator rights).
3. Start it. On the first start, Windows may warn you ("Windows protected your PC") because the EXE is not code-signed: click "More info" and then "Run anyway". The program creates its settings and log under `%LOCALAPPDATA%\Monitor Dimmer` (`Configurations` and `TraceLogs`).
4. Click the tray icon to open the window and use the "Monitors" page to check which number belongs to which monitor, and adjust the profiles.

Requirements: Windows 10 or 11 (.NET Framework 4.5 or later is included) and monitors that support DDC/CI (usually switchable in the monitor menu).
For actions such as "Stop service" the program needs administrator rights (autostart with administrator rights: "Start with Windows" in the tray menu or on the "General" page).

## Building it yourself

Run `Erstellen.bat` in the main folder. It uses the C# compiler of .NET Framework 4 that comes with Windows – Visual Studio is not required.
The version (Major.Minor.Year.MonthDay) is counted up automatically, the previous EXE is backed up under `Backup`, and the screenshots in `Screenshots` are recreated.

## Project structure

| Path | Content |
|---|---|
| `Quellcode\` | C# source files (WinForms, .NET Framework 4) and `app.manifest`; all user texts in German and English are in `Texte.cs` |
| `Resources\` | Icon, GS logo, start configuration `Default.xml` and sample data `Demo.xml` for the screenshots (embedded into the EXE) |
| `Screenshots\` | Images for this page, light and dark (created by `Erstellen.bat`) |
| `Erstellen.bat` | Build script |
| `Liesmich.txt` | Full description and version history (German) |
| `Readme.txt` | Manual in English (without version history) |

At run time, the program creates the folders `Configurations\` (settings and their backups) and `TraceLogs\` (log) under `%LOCALAPPDATA%\Monitor Dimmer`. Up to version 2.59 they were next to the EXE; they are moved automatically on the first start.

## License

GNU General Public License v3.0 or later – see [LICENSE](LICENSE).

Exception: the GS logo (`Resources\GS-Logo.png`) is not covered by this license. All rights reserved; it may only be redistributed unchanged together with the program.

This project is not affiliated with Microsoft, NVIDIA or Meta. Trademarks mentioned belong to their respective owners.

## Author

Günther Schoder · [www.westmc002.de](https://www.westmc002.de)