# M Hub

**M Hub** is a Windows app for Mad Catz mice, in place of the discontinued Mad Catz software: assign every button, build macros, and switch profiles with the app you are using. It supports the M.O.U.S.9 today, and other Mad Catz devices can be added without writing code: see [Adding a device](CONTRIBUTING.md).

> M Hub is an independent, free project for people who still use their Mad Catz devices. It is not affiliated with, endorsed by or supported by Mad Catz. Mad Catz, M.O.U.S.9 and the names of other devices are trademarks of their owners and are used here only to say which devices M Hub works with.

![M Hub's Buttons page: profiles on the left, the M.O.U.S.9 with each button's assignment in the middle, and the Wing button's shortcut, Alt + F4, on the right](screenshot.png)

## Install

Download `MHub-<version>.zip` from the [latest release](../../releases/latest), unpack it into a folder of its own, and start `MHub.exe`. There is nothing to install. It needs Windows 10 or 11 with .NET Framework 4.7.2 or later, which current versions of Windows include.

The file is not signed, so Windows may show a SmartScreen warning the first time.

**Portable:** settings are saved in that same folder, next to `MHub.exe`. Copy or move the folder as a whole. If it is somewhere that can't be written to, such as Program Files, settings go to `%APPDATA%\M Hub` instead. Settings > Settings folder shows where they are.

**Update:** in Settings, under Updates, press **Check now**, or switch on **Update automatically**. By hand: exit M Hub from its icon next to the clock, unpack the new zip into the same folder and replace `MHub.exe`, then start it. Your settings stay.

Coming from Mouse9, the earlier name of this app: M Hub copies its settings from `%APPDATA%\Mouse9` on the first start, and closes Mouse9 if it is still running.

## What it does

- **Buttons:** keyboard shortcuts, macros, mouse actions, text, opening apps or links, switching profiles, precision aim, or nothing at all. A second set of assignments is available while a shift button is held.
- **Macros:** record keys or build them step by step. Play once, repeat while held, switch on and off, or run separate steps for press, hold and release.
- **Profiles:** pick an app from the list of installed and open apps, and its profile switches on whenever that app is in front. The taskbar, Start, Alt+Tab and similar parts of Windows do not count as switching apps. Rename in place (F2 or double-click), right-click for more, export and import single profiles. Turn a profile off to keep it without using it: its apps get the default profile until you turn it on again.
- **Hover activation (X-Mouse):** turn Windows' "activate the window under the pointer" on or off, set its delay (100 ms unless Windows already has one) and whether the window comes to the front. Windows leaves out the desktop, so while auto switch is on, M Hub activates it once the pointer rests there, and the desktop's profile applies. M Hub shows what Windows is set to, follows changes made elsewhere, and warns while it is off, because shortcuts and profiles then follow the last clicked window instead of the one under the pointer.
- **Undo:** Ctrl+Z, or the Undo button after a delete, takes back the last change.
- **Backups:** every change is copied to your OneDrive folder, or any folder you choose. The last 30 versions per PC are kept.
- **Old profiles:** imports `.pr0` files from the original Mad Catz software.
- **Devices:** shows one Mad Catz device at a time and switches to the one that is connected.
- **Start with Windows:** switching it off keeps the startup entry but turns it off, as Task Manager does. **Remove startup entry** deletes it from the registry.
- **Updates:** switch on **Update automatically** in Settings and M Hub installs new releases from this repository by itself, checking the download against GitHub's checksum, and restarts into them once you have been away from the PC for two minutes. While it is off, M Hub only goes online when you press **Check now**.
- **Light:** next to the clock M Hub keeps about 3 MB of memory in use and needs no measurable CPU while the mouse is still. Half a minute after start, or after the window closes, it hands everything else back to Windows. An open window does the same a few seconds after it is drawn, and again a few seconds after you switch to another window or minimise it. The window is drawn without the graphics card, so the graphics driver is never loaded. Macros and shortcuts ask Windows for its 1 ms timer only while they run, instead of keeping the whole PC on it.
- **All 12 buttons of the M.O.U.S.9:** Windows passes on only five mouse buttons. Click **Set up the extra buttons** once per PC, with the mouse connected, and approve the Windows prompt. This adds a small user-mode driver of M Hub's (in `Driver`) on top of Windows' own Bluetooth mouse driver. It copies the wheel tilts, Centre, Wing, Precision aim and the thumb wheel to M Hub, and changes nothing else. Secure Boot and Memory Integrity stay on. Settings > Extra buttons and DPI removes it again.
- **DPI for the M.O.U.S.9:** its sensor is fixed at about 990 DPI, so the same driver scales the mouse's movement before Windows sees it. Each profile sets its own DPI, from 50 to 4000, for this mouse only. It switches with the profile and goes back to the sensor's own when M Hub exits. With the driver from 0.14, click **Update the driver for DPI** once.

Settings and backups are plain text, so don't store passwords in "Type text".

## Known limits

- **Button check** needs you at the PC itself, because Remote Desktop does not pass the mouse's signals on.
- The extra-button driver is signed with M Hub's own certificate. Setting it up adds that certificate to the PC's trusted list. Its private key was deleted right after signing, so nothing else can be signed with it. Updating or removing the driver takes earlier versions and their certificates off again.
- Apps that run as administrator only get your assignments if M Hub does too. Settings has a button to restart it that way.

## Build

Needs the Visual Studio Build Tools with MSBuild and the .NET Framework 4.7.2 targeting pack. Exit M Hub first if it runs from `bin`.

```powershell
.\build.ps1         # builds bin\MHub.exe
.\build.ps1 -Test   # builds and runs the self-test
```

The signed driver files in `Driver` are built into `MHub.exe` as they are. `Driver\build.ps1` shows how they were made, with the WDK NuGet package `Microsoft.Windows.WDK.x64`. A changed driver needs a new certificate, because the old key no longer exists.

[AGENTS.md](AGENTS.md) has notes for developers and coding agents: how M Hub fits together, its rules, testing, releasing, and what was tried for the M.O.U.S.9's extra buttons and DPI.

## License

[MIT](LICENSE): free to use, change and share, also in other projects, as long as the licence text comes along.
