# Stykker Display

Turns single displays on and off from the tray, for example a TV that is not always on. It remembers the choice and
sets it again after a restart. Part of the Stykker suite. Windows only; WinForms and the Windows display API
(`QueryDisplayConfig` / `SetDisplayConfig`), no packages.

## What it does

- **Tray menu** (left or right click): every connected display with a check when it is on. A click turns it on or off.
  The last display that is on cannot be turned off.
- **Off** takes the display out of the desktop (like "Disconnect this display" in the Windows settings). The
  resolution and position it had are remembered.
- **On** extends the desktop to it again, with the remembered resolution and position. Without a remembered one,
  Windows picks them.
- **Remembered across restarts:** the choice per display is kept in `%LOCALAPPDATA%\Stykker\Display\settings.json`,
  keyed by the device path of the display, which stays the same across restarts (unlike `\\.\DISPLAY1`). At start the
  tray sets every remembered display to its state, and again for 30 s, because Windows sometimes restores the layout
  late after sign-in or after waking up.
- **A display that appears** (the TV is switched on and Windows adds it by itself) is set to its remembered state.
- **Changed in the Windows settings:** a display that was already there and is switched there counts as the new choice.
- **Start with Windows:** a menu entry; an entry under `HKCU\…\CurrentVersion\Run`, only for the user.
- One tray per user. A log is kept in `display.log` next to the settings.

## Command line

For a desktop shortcut with a key combination:

```
StykkerDisplay --list
StykkerDisplay --toggle SAMSUNG
StykkerDisplay --on SAMSUNG
StykkerDisplay --off SAMSUNG
StykkerDisplay --apply
```

The name matches the display name (whole, then part), then the device path. A command changes the remembered choice
the same way the tray does.

## Build

```bash
dotnet build display/StykkerDisplay.slnx
```
