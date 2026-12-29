<img src="assets/icon.svg" width="64" height="64" alt="">

# Wintools

Puts the settings Windows hides in old dialogs and text files into one modern app.

> [!NOTE]
> Wintools is entirely vibe coded. An AI agent wrote the code, the icon, the website and this README from the instructions of a human, who did not review the code line by line. It changes Windows settings, so read the code before you trust it with a PC that matters.

- **Variables:** add, edit and turn off environment variables. What is off stays in the list, so one click brings it back. Lists such as `Path` get a line for each entry, with a switch of its own and a warning for missing folders.
- **Startup:** everything that starts by itself, including scheduled tasks and services that the Settings app does not show.
- **Services:** which ones run and when they start.
- **Network:** usage per app, open ports, active connections, DNS servers and a connection test.
- **SSH:** saved connections, keys, sending a new key to a server while you add it, and signing in to this PC from other devices.
- **Sign-in:** start straight to the desktop, ask after sleep, lock screen.
- **Right-click menu:** turn off what apps have added.
- **Hosts file:** add entries and turn them on and off.

## Install

Download the installer from [wintools.mcquenji.dev](https://wintools.mcquenji.dev). It needs Windows 11 on a 64-bit PC. The app is not signed, so Windows shows a warning: click "More info", then "Run anyway".

Wintools checks the GitHub releases for updates every six hours and installs them itself.

## How it works

Wintools never runs as administrator. The first change that needs it starts a second copy with those rights, which Windows asks about once. That copy accepts only the commands in `AdminCommand.cs`, only from the app that started it, and ends with it.

Where Windows has a way to turn something off, Wintools uses it, so the Settings app and Task Manager show the same state. Windows has none for variables. Those move to `%LOCALAPPDATA%\Wintools\turned-off-variables.json`, which stays when Wintools is uninstalled.

The password for signing in automatically is kept in the protected storage of Windows (LSA), not in the registry as plain text.

## Develop

```powershell
dotnet run --project tests/Wintools.Core.Tests
dotnet build src/Wintools.App -p:Platform=x64
.\scripts\pack.ps1 -Version 0.1.0    # installer and update package in artifacts\releases
.\scripts\screenshots.ps1 -Out C:\Temp\shots -Shots 'variables|dark', 'hosts|light|480x800|add'
```

These environment variables are for tests:

| Variable | Effect |
| --- | --- |
| `WINTOOLS_DEMO=1` | Made-up content in memory. Nothing on the PC changes |
| `WINTOOLS_DATA` | Another folder for the settings and what is turned off |
| `WINTOOLS_PAGE`, `WINTOOLS_OPEN`, `WINTOOLS_SIZE` | Opens a page, a dialog on it, and the window at a size |
| `WINTOOLS_UPDATES` | A folder with packages, to test an update before releasing it |

`screenshots.ps1` runs the app on a desktop that is never shown, so it does not disturb anyone at the PC.

A push to `main` that touches the app publishes a release, with the version taken from the commit messages (`feat:`, `fix:`). A push that touches `site/` deploys the website.

- `src/Wintools.Core`: reads and changes Windows, without any UI
- `src/Wintools.App`: WinUI 3 app
- `site`: the website, with pictures taken by `screenshots.ps1`

## License

[MIT](LICENSE). The font on the website is Gabarito, under the [SIL Open Font License](site/gabarito-license.txt).

Created in [T3 Code](https://t3.codes).
