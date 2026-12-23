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
- **Arrangement remembered:** when the arrangement (position of each display) has been unchanged for about 12 s, it is
  kept per set of active displays (with the TV it can be different than without). After start and after waking up
  (standby, screens back on) it is set again for 30 s, because Windows sometimes swaps the displays then.
- **Automatic** (a switch on the hub page, its tile and the tray menu): off means nothing happens by itself, neither the
  on/off state nor the arrangement is kept, and nothing is adopted or remembered. Switching by hand still works. Turned
  on again, it acts like a start. Kept in `settings.json` (`Automatic`), for app and module.
- **Primary display:** in Windows the primary display is the one at the origin of the desktop (0,0). Its position is
  part of the arrangement, so it is remembered and set again with it. The hub page marks it.
- **Events:** the hub page has a button that shows the last 200 lines of `display.log`, newest first.
- **A display that appears** (the TV is switched on and Windows adds it by itself) is set to its remembered state.
- **Changed in the Windows settings:** a display that was already there and is switched there counts as the new choice.
- **Start with Windows:** a menu entry; an entry under `HKCU\…\CurrentVersion\Run`, only for the user.
- One tray per user. A log is kept in `display.log` next to the settings.

## In the Stykker hub

The hub (StykkerHub-Server) loads Display as a module, in its own process: the page is at `/display/` of the hub,
and the hub's overview has a tile with one switch per display. App and module share the settings above.

- If the app runs when the hub starts, the hub asks it to close (after 10 s it ends it) and says so on the tile.
- If the app is started while the hub has Display, it does not start a second time: it says so and opens the hub.
- Switching from the hub needs the admin role for Display on that device; this PC is always admin.

Projects: `StykkerDisplay.Core` (the logic), `StykkerDisplay` (the app with the tray), `StykkerDisplay.Module`
(the module for the hub).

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
