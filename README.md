# Blackglass Trace

A fast, modern log viewer for Windows, built for the people who read CMTrace-format logs all day: Configuration Manager, Intune Management Extension, PSAppDeployToolkit, and anything else that writes the same format.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/trace-dark.png">
  <img alt="Blackglass Trace showing a log with warnings and a failed install selected" src="docs/images/trace-light.png">
</picture>

> **Download** the installer or the portable zip from the [latest release](https://github.com/blackglass-software/trace/releases/latest). The files are not code signed yet: signing is planned once the app has a track record to show. Until then, Windows may show a SmartScreen prompt for a downloaded file: choose **More info**, then **Run anyway**. A PC with Smart App Control switched on will refuse to run it. An install through Intune or Configuration Manager is not prompted.

## What it does

- **Opens enormous logs quickly.** Files are indexed, not loaded whole. A 1.5 GB log shows its first entries in a couple of seconds and stays smooth to scroll.
- **Follows logs as they are written,** including an entry that is only half on disk, and carries on if the log is truncated or replaced.
- **Tabs, in one window.** Opening another log, from Explorer or anywhere else, adds a tab to the window you already have. A log that is already open is brought forward, never opened twice.
- **Merged tabs.** Put several logs in one tab and read them as a single timeline. Tick boxes show and hide each file.
- **Side by side.** Put two logs next to each other in one tab and line them up by time: entries from the same moment sit level, and a blank row shows where one log has nothing while the other is busy. Both sides scroll together.

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/trace-side-by-side-dark.png">
    <img alt="Blackglass Trace showing two logs side by side, aligned by time: a failed install selected on the left sits level with the installer's own errors on the right" src="docs/images/trace-side-by-side-light.png">
  </picture>

- **Filtering that never gets in your way.** Type in the quick filter and the view updates in the background without taking focus from the box. Keep a filter with `+`, and switch each kept filter between showing and hiding its matches.
- **Filters from what you are looking at.** Right-click an entry to show only or hide its component, show only its thread, or show everything after or before its time. Three switches show or hide information, warnings and errors.
- **Find** steps through matches without hiding the entries around them.
- **A severity strip** beside the scroll bar marks where the warnings and errors are. Click it to jump there.
- **Light and dark themes,** following the Windows setting.
- **Settings that cannot break the app.** A damaged settings file, or a recent file that no longer exists, falls back quietly instead of stopping the app starting.
- **No telemetry.** The app does not phone home.

## Formats

| Format | Example sources |
| --- | --- |
| CMTrace (`<![LOG[...]LOG]!>`) | Configuration Manager client and server logs, Intune Management Extension, PSAppDeployToolkit |
| Legacy SMS (`$$<`) | Older Configuration Manager components |
| Plain text | Anything else, shown line by line with the empty columns removed |

UTF-8, UTF-16 and ANSI files are all read. Entries that span several lines, are cut short, or share a line with another entry are handled.

## Using it

| To | Do this |
| --- | --- |
| Open logs | `Ctrl+O`, or drop files on the window. Tick "Merge into the current tab" in the Open dialog, or hold `Ctrl` while dropping, to add them to the current tab. |
| Open a recent log | Click it in the Recent list. `Ctrl`+click merges it into the current tab. |
| Merge two open tabs | Hold `Ctrl` and drag one tab onto the other, or right-click a tab and use "Merge into". |
| Show two logs side by side | Right-click a tab and use "Side by side with", or right-click a file under "Files in this tab" and choose "Show on the right". Untick "Align by time" to scroll each side on its own. "Merge the two sides" puts them back into one timeline. |
| Split a merged tab | Right-click the tab and choose "Split into separate tabs", or right-click one file under "Files in this tab" and choose "Move to its own tab". |
| Reorder tabs | Drag them, or `Ctrl+Shift+PageUp` and `Ctrl+Shift+PageDown`. |
| Switch and close tabs | `Ctrl+Tab`, `Ctrl+W`, or middle-click a tab. `Ctrl+Shift+W` closes every tab. |
| Quick filter | `Ctrl+E`. `Ctrl+Enter` keeps it in the filter list. `Esc` or the clear button clears it. |
| Find | `Ctrl+F`, then `Enter` or `F3` for the next match and `Shift` for the previous one. |
| Copy entries | Select them and press `Ctrl+C` for each entry's time, component and text, or `Ctrl+Shift+C` for the text alone. Both are also on the right-click menu. |

## Installing

Windows 10 or Windows 11, x64. Nothing else needs installing first: the .NET runtime is built in.

### MSI

The installer is per-machine and asks no questions, so it suits Intune, Configuration Manager and similar tools as it is. Run by hand, it shows its progress and then a last screen saying it worked, with a tick box to start the app. Run silently, it shows nothing and does not start the app.

```
msiexec /i BlackglassTrace-<version>-x64.msi /qn
msiexec /x BlackglassTrace-<version>-x64.msi /qn
```

It installs to `C:\Program Files\Blackglass\Trace`, adds a Start menu shortcut, and registers the app as able to open `.log` and `.lo_` files. Installing a newer version replaces the older one, with no restart.

The installer does not make itself the default app for `.log` files, because Windows reserves that choice for the user or an administrator. Users can choose it under **Open with**. To set it for everyone, use a default app associations file containing:

```xml
<Association Identifier=".log" ProgId="BlackglassTrace.Log" ApplicationName="Blackglass Trace" />
```

and apply it with the `DefaultAssociationsConfiguration` policy or `dism /online /Import-DefaultAppAssociations:<file>`.

### Portable

Unzip the portable zip anywhere and run `BlackglassTrace.exe`. It makes no changes outside its own folder apart from its settings file.

### Settings

Each user's window layout, recent files and kept filters are in `%LocalAppData%\Blackglass\Trace\settings.json`. Deleting the file resets them.

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet build Trace.slnx
dotnet test Trace.slnx
dotnet run --project src/Blackglass.Trace -- "C:\path\to\file.log"
```

To build the installer and the portable zip into `artifacts\release`:

```
powershell -NoProfile -ExecutionPolicy Bypass -File build\build-release.ps1
```

The installer is built with the WiX Toolset 5, which is restored automatically.

## Code signing policy

Releases are not code signed yet: signing is planned once the app has a track record to show. How they are built, who can approve them and the privacy statement are in the [code signing policy](docs/code-signing-policy.md).

## Licence


[MIT](LICENSE)
