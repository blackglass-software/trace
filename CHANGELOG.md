# Changelog

All notable changes to Blackglass Trace are recorded here. Versions follow [Semantic Versioning](https://semver.org/).

## 1.1.0

- Right-clicking a selection of several entries now shows a menu, where before it showed nothing. It offers **Copy**, which is what `Ctrl+C` does.
- New **Copy text only**, on the right-click menu and as `Ctrl+Shift+C`, for one entry or several: the text of each entry, one to a line, without its time and component.
- The right-click menu shows the keyboard shortcut beside **Copy** and **Copy text only**.
- Copied text no longer ends with an extra line break after the last entry.

## 1.0.1

- Installing a new version, or removing Trace, while it is open no longer pauses on "Validating install". On a PC where an organisation's policy switches off Windows' Restart Manager, that pause could last over a minute. The installer now closes Trace first.
- A silent upgrade no longer leaves an open copy of Trace running the old version, with the old files waiting for a restart of the PC to be removed.

## 1.0.0

The first release.

### Viewing

- Reads CMTrace-format logs, the older `$$<` format and plain text, in UTF-8, UTF-16 and ANSI.
- Handles entries that span several lines, are cut short, or share a line with another entry.
- Indexes files instead of loading them whole, so very large logs open quickly and show their first entries while the rest is still being read.
- Follows logs as they are written, including an entry that is only partly on disk, and carries on when a log is truncated or replaced.
- Never keeps a log open. The file is opened for the instant of each read and closed again, so sync tools and anything else that replaces the file or needs sole use of it are never refused.
- Keeps up with logs that OneDrive or another sync tool brings up to date by swapping in a new copy of the file.
- Status icons for information, warnings and errors, with a strip beside the scroll bar showing where the warnings and errors are.
- Light and dark themes that follow the Windows setting.

### Working with several logs

- Tabs in a single window. Opening a log from Explorer adds a tab to the window that is already open, and a log that is already open is never opened twice.
- Several logs merged into one tab as a single timeline, with a tick box to show or hide each file.
- Two logs side by side in one tab. With "Align by time" ticked the two sides scroll together and entries from the same moment (within a second) share a row, with a blank row wherever one log has nothing. Filters apply to both sides, and Find searches the side that was last clicked.
- Tabs can be reordered by dragging, merged by dragging one onto another with `Ctrl` held, and split apart again.
- A tab menu with Close multiple (other tabs, all to the left, all to the right, all tabs), Merge into, Side by side with, Split into separate tabs, Copy path and Show in Explorer. `Ctrl+Shift+W` closes every tab.
- A Recent list. `Ctrl`+click merges a recent log into the current tab. A long path is shortened in the middle, so the file name can always be read.
- An Open dialog that starts beside the log being looked at, can merge the chosen files into one tab, and can open a cloud-only file in a synced folder on another computer, which Windows' own Open dialogs can refuse with "The request is not supported".

### Finding things

- A quick filter that updates in the background without taking focus from the box, with a button to clear it.
- A filter list, where each kept filter can show or hide its matches.
- Filters made from an entry: its component, its thread, or everything after or before its time.
- Switches to show or hide information, warnings and errors.
- Find, which steps through matches without hiding the entries around them.

### Installing

- A per-machine MSI that asks no questions, suitable for Intune and Configuration Manager, which registers the app for `.log` and `.lo_` files without taking over as the default. Run by hand it ends on a screen saying the install succeeded, with a tick box to start the app. Run silently it shows nothing and does not start the app.
- A portable zip that needs no installation.
- The .NET runtime is built in, so nothing else needs installing first.
- Every build installs the MSI, starts the app and removes the MSI while the app is running, and fails if anything is left behind or a restart is asked for.

### Known limitations

- The release files are not yet code signed. Windows may show a SmartScreen prompt for a downloaded file, and a PC with Smart App Control switched on will refuse to run it.
- x64 only.
