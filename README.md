# MC-Hub

**Mouse9** is a Windows app for the Mad Catz M.O.U.S.9. It replaces the discontinued Mad Catz software: assign every button, build macros, and switch profiles with the app you are using.

<p><img src="Assets/mouse-top.svg" height="260" alt="M.O.U.S.9 from above"> <img src="Assets/mouse-side.svg" height="200" alt="M.O.U.S.9 from the thumb side"></p>

## Install

Download `Mouse9.exe` from the [latest release](../../releases/latest) and start it. There is nothing to install. It needs Windows 10 or 11 with .NET Framework 4.7.2 or later, which current versions of Windows include.

The file is not signed, so Windows may show a SmartScreen warning the first time.

To update, replace `Mouse9.exe` with the new one and start it. It closes the older copy if that one was started from the same file.

## What it does

- **Buttons:** keyboard shortcuts, macros, mouse actions, text, opening apps or links, switching profiles, precision aim, or nothing at all. A second set of assignments is available while a shift button is held.
- **Macros:** record keys or build them step by step. Play once, repeat while held, switch on and off, or run separate steps for press, hold and release.
- **Profiles:** pick an app from the list of installed and open apps, and its profile switches on whenever that app is in front. The taskbar, Start, Alt+Tab and similar parts of Windows do not count as switching apps. Rename in place (F2 or double-click), right-click for more, export and import single profiles.
- **Hover activation (X-Mouse):** turn Windows' "activate the window under the pointer" on or off, set its delay (100 ms unless Windows already has one) and whether the window comes to the front. Mouse9 shows what Windows is set to, follows changes made elsewhere, and warns while it is off, because shortcuts and profiles then follow the last clicked window instead of the one under the pointer.
- **Undo:** Ctrl+Z, or the Undo button after a delete, takes back the last change.
- **Backups:** every change is copied to your OneDrive folder, or any folder you choose. The last 30 versions per PC are kept.
- **Old profiles:** imports `.pr0` files from the original Mad Catz software.

Settings are in `%APPDATA%\Mouse9`. They are plain text, and so are the backups, so don't store passwords in "Type text".

## Known limits

- Not yet tested with button presses from a real M.O.U.S.9. The self-test uses simulated input.
- Windows normally passes on only the first five mouse buttons. Whether the others arrive without a driver is still open. **Button check** in the app shows it. Run it at the PC itself, because Remote Desktop does not pass the mouse's signals on.
- The "WingButton" of the old software is taken to be the black button left of the left click. **Button check** confirms it.
- Apps that run as administrator only get your assignments if Mouse9 does too. Settings has a button to restart it that way.

## Build

Needs the Visual Studio Build Tools with MSBuild and the .NET Framework 4.7.2 targeting pack. Exit Mouse9 first if it runs from `bin`.

```powershell
.\build.ps1         # builds bin\Mouse9.exe
.\build.ps1 -Test   # builds and runs the self-test
```
