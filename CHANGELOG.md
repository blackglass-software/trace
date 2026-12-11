# Changelog

All notable changes to Blackglass Trace are recorded here. Versions follow [Semantic Versioning](https://semver.org/).

## Unreleased

- The installer now ends on a screen saying the install succeeded, with a "Start Blackglass Trace" tick box. A silent install (`/qn`, `/qb`) shows nothing and does not start the app, as before.
- The quick filter has a button to clear it, beside the `+`.
- A long path in the Recent list is now shortened in the middle, so the file name can always be read. Pointing at an entry shows the whole path.
- The version in the status bar is written with a "v".
- The Open dialog can now open a cloud-only file in a synced folder on another computer. Windows used to try to fetch the file first and fail with "Error 0x80070032: The request is not supported"; the dialog now tells Windows that only the path is wanted.
- Two logs can be shown side by side in one tab. Right-click a tab and choose "Side by side with", or right-click a file in a merged tab and choose "Show on the right". With "Align by time" ticked the two sides scroll together and entries from the same moment (within a second) share a row, with a blank row wherever one log has nothing. Filters apply to both sides, and Find searches the side that was last clicked.
- `Ctrl`+click on a log in the Recent list merges it into the current tab.
- The window title now follows the tab's name when files are merged in or moved out of the tab that is showing.
- Every build now installs the MSI, starts the app and removes the MSI while the app is running, and fails if anything is left behind or a restart is asked for.
- The viewer no longer keeps a log open while it is being viewed. It opens the file for the instant of each read and closes it again, so sync tools and anything else that replaces or needs sole use of the file are never refused. OneDrive used to report "This file is in use" for a log that was open in the viewer.
- Logs kept in step by OneDrive or another sync tool now update as they change. The sync tool replaces the file with a new copy, and the viewer used to keep watching the old one until the log was reopened.
- The tab menu is now a proper menu with submenus: Close multiple (other tabs, all to the left, all to the right, all tabs), Merge into, Split into separate tabs, Copy path and Show in Explorer. Files in a tab have Copy path and Show in Explorer too.
- `Ctrl+Shift+W` closes every tab.
- The version is shown at the end of the status bar.
- The Open dialog starts in the folder of the log being looked at, instead of wherever the app was started from.
- The "Open files" pane is now "Files in this tab", and the app says "tab" throughout where it used to say "view".

## 0.1.0


The first release.

### Viewing

- Reads CMTrace-format logs, the older `$$<` format and plain text, in UTF-8, UTF-16 and ANSI.
- Handles entries that span several lines, are cut short, or share a line with another entry.
- Indexes files instead of loading them whole, so very large logs open quickly and show their first entries while the rest is still being read.
- Follows logs as they are written, including an entry that is only partly on disk, and carries on when a log is truncated or replaced.
- Status icons for information, warnings and errors, with a strip beside the scroll bar showing where the warnings and errors are.
- Light and dark themes that follow the Windows setting.

### Working with several logs

- Tabs in a single window. Opening a log from Explorer adds a tab to the window that is already open, and a log that is already open is never opened twice.
- Several logs merged into one tab as a single timeline, with a tick box to show or hide each file.
- Tabs can be reordered by dragging, merged by dragging one onto another with Ctrl held, and split apart again.

### Finding things

- A quick filter that updates in the background without taking focus from the box.
- A filter list, where each kept filter can show or hide its matches.
- Filters made from an entry: its component, its thread, or everything after or before its time.
- Switches to show or hide information, warnings and errors.
- Find, which steps through matches without hiding the entries around them.

### Installing

- A per-machine MSI with no prompts, suitable for Intune and Configuration Manager, which registers the app for `.log` and `.lo_` files without taking over as the default.
- A portable zip that needs no installation.
- The .NET runtime is built in, so nothing else needs installing first.

### Known limitations

- The release files are not yet code signed. Windows may show a SmartScreen prompt for a downloaded file, and a PC with Smart App Control switched on will refuse to run it.
- x64 only.
