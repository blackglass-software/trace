# Blackglass Trace

A fast, modern log viewer for Windows, built for the people who read CMTrace-format logs all day: Configuration Manager, Intune Management Extension, PSAppDeployToolkit, and anything else that writes the same format.

> **Status: early development.** There is no release yet. The first release will be announced here.

## Why another log viewer

The existing viewers do the job, but each has rough edges that add up over a working day. Blackglass Trace is being built to fix them:

- **Dark mode that is a first-class citizen**, alongside a light theme, following the Windows setting by default.
- **Filtering that never gets in your way.** Type freely; results update in the background without stealing focus or blocking the UI.
- **Settings that cannot break the app.** A damaged or outdated settings file falls back to defaults instead of preventing launch.
- **A recent-files list that is actually useful**, with pinning and search.
- **Enormous logs handled properly.** Files are indexed, not loaded whole, so a multi-gigabyte log opens quickly and scrolls smoothly.
- **Live tailing** of logs that are still being written, including across log rollover.

## Design principles

These are the goals the project is being built to. None of it is released yet.

- **Rock-solid parsing.** Malformed, truncated, multi-line and mixed-encoding entries are expected, not exceptional, and the parser is developed test-first against them.
- **No unnecessary dependencies.** A single self-contained executable, with nothing else to install.
- **Enterprise-friendly deployment.** Silent install and uninstall, per-machine installation, and no first-run prompts.
- **No telemetry.** The app does not phone home.

## Planned formats

| Format | Example sources |
| --- | --- |
| CMTrace (`<![LOG[...]LOG]!>`) | Configuration Manager client and server logs, Intune Management Extension, PSAppDeployToolkit |
| Legacy SMS (`$$<`) | Older Configuration Manager components |
| Plain text | Anything else, shown line by line |

## Requirements

- Windows 10 or Windows 11, x64 or ARM64

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet build Trace.slnx
dotnet test Trace.slnx
```

To run the app from source:

```
dotnet run --project src/Blackglass.Trace -- "C:path	oile.log"
```

The app is at an early stage. It has tabs, merged views of several logs, a filter list, find, and light and dark themes. Installers and releases are still to come.

## Licence

[MIT](LICENSE)
