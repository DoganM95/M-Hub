# Notes for developers and coding agents

What the code alone doesn't tell you: how M Hub fits together, the rules it keeps, how to test and release it, and what was already tried and ruled out. The [README](README.md) covers using and building it, [CONTRIBUTING.md](CONTRIBUTING.md) covers adding a device.

## Layout

| File | What it does |
|---|---|
| `App.xaml.cs` | Start-up and arguments, tray icon, single instance, saving, backups, undo, update timing, handing memory back, `Autostart` (the `Run` key plus `StartupApproved`) |
| `MainWindow.xaml(.cs)` | The window. Pages are built in code, and only the page in front is built |
| `Engine.cs` | The active profile and what each control does: keys, macros, mouse actions, shift layer, pointer speed, DPI. It keeps its own copy of the settings (`Load`), so an edit never changes a profile halfway through a press |
| `Input.cs` | Listens to the mouse on its own high-priority thread. Raw input knows which mouse sent a click but can't block it; a low-level hook can block it but can't tell the mice apart, so the two are matched (see the class comment). Also follows the app in front, reads the mouse's vendor channel, and activates the desktop for hover activation |
| `Native.cs` | Windows calls: sending input, the app in front, pointer speed, hover activation, HID, staying light |
| `Model.cs` | `Config`, `Profile`, `Binding`, `Macro`, and `Store`: config.json, backups, export and import |
| `Device.cs`, `Devices/<id>/` | Device descriptions and drawings, built into the exe. See CONTRIBUTING.md |
| `Filter.cs`, `Driver/` | The M.O.U.S.9's buttons 6-12 and DPI, through a small user-mode driver (below) |
| `Updater.cs` | Updates from GitHub releases (below) |
| `OldProfiles.cs` | Imports the original Mad Catz software's `.pr0` files |
| `SvgArt.cs` | Draws a device's SVG as WPF shapes. It reads only what CONTRIBUTING.md lists |
| `Keys.cs` | Key names and the common shortcuts list |
| `SelfTest.cs` | `MHub.exe --selftest` |
| `tools/` | Scripts that measure memory and CPU (below) |

Arguments: `--tray` starts in the tray, as autostart does. `--data <folder>` keeps settings in another folder; every test uses it, so tests never touch real settings. `--selftest <report> [--old <folder of .pr0 files>]` runs the self-test. `--filter install|remove` is the elevated half of the driver setup. `--updated` and `--restart` are passed by the updater.

## Rules

- **One file, nothing to install.** .NET Framework 4.7.2, which every Windows 10 and 11 has. No NuGet packages.
- **64-bit only** (`Prefer32Bit` false): the driver can't be installed from a 32-bit process.
- **Portable.** Settings live next to `MHub.exe`: `config.json`, `config.json.bak`, `button-check.json`, `log.txt` (kept under 256 KB, the one before in `log.old.txt`). If that folder is read-only, they go to `%APPDATA%\M Hub`. Updating means replacing the exe.
- **No personal data in the repo or a release.** `PathMap` in `MHub.csproj` keeps local folder names out of the exe. Commit with a GitHub noreply address. Before publishing, search the exe for user names and local paths.
- **Light.** Measured with `tools/` on Windows 11 at 125% scaling:
  - About 2-3 MB private memory in the tray, and with the window in the background. About 28 MB while the window is being used.
  - M Hub hands back memory it isn't using (`Native.Trim`: a full GC, then `SetProcessWorkingSetSize(-1, -1)`): 30 s after starting in the tray or after the window closes, 3 s after the window is drawn, 5 s after it goes behind another window or is minimised.
  - The window is drawn by the CPU (`RenderMode.SoftwareOnly`), so the graphics driver is never loaded and stays out of memory.
  - The 1 ms timer (`timeBeginPeriod`) is on only while a macro or a shortcut's key gap runs. `Native.KeepTimerPrecision` stops Windows 11 from ignoring it in a process with no visible window.
  - Idle CPU is under 0.1% of one core, almost all of it Windows delivering mouse movement.
- **The input thread runs for every mouse movement.** Allocate nothing there and never block: a slow low-level hook makes every mouse lag, and Windows silently removes it. Anything slow goes to the thread pool. The low-level hook is installed only while the profile remaps something.
- **Tests never change Windows settings.** The self-test uses `--data` and puts the pointer speed back. When measuring with a copy of real settings, set `PointerSpeed` and `Dpi` to 0 in the copy (`tools/memory.ps1` does).
- **Old names stay where something depends on them:** the namespace `MCHub`, the mutex and event names (`MCHub.Single`, `MCHub.Show`), the driver `MCHubFilter` and its provider "MC Hub" inside the signed package, and `CloseOldNames` (Mouse9, MC Hub). Renaming them breaks updates from older versions or the signed driver.
- **`Driver/mchubfilter.inf` must stay byte-exact** (`.gitattributes`): the signed catalog holds its hash.
- **Text in the app** is short, plain and says what will happen. Code comments say why.

## Testing

```powershell
.\build.ps1 -Test
```

This builds `bin\MHub.exe` and runs the self-test, about a minute. Exit M Hub first if it runs from `bin`. To build somewhere else: `MSBuild MHub.csproj /p:OutputPath=<folder>\ /p:IntermediateOutputPath=<folder>\obj\`, then `MHub.exe --selftest report.txt --data <empty folder>`.

- The live part sends input with `SendInput` and records what M Hub does with it, holding it back so nothing reaches other apps. Don't touch the mouse or keyboard meanwhile.
- It needs an unlocked desktop with a normal window in front. If an administrator window such as Task Manager is in front, Windows (UIPI) drops the input, and dozens of checks fail at once with "got []" or "-1 ms". A locked or disconnected session does the same. The report's `foreground app:` line names the window. Run again with a normal window in front.
- The self-test can't cover the real mouse's signals (use **Button check** in the app, at the PC itself: Remote Desktop doesn't pass the mouse's signals on), the driver, activating the desktop, or how the window looks.

## Releasing

1. Raise `AssemblyVersion` in `App.xaml.cs`. The window shows it at the bottom.
2. Build, and get **ALL PASSED** from the self-test.
3. Commit and push to `main`.
4. Zip only `MHub.exe` as `MHub-<version>.zip`, and search the exe for personal data.
5. `gh release create v<version> MHub-<version>.zip --title "M Hub <version>" --notes-file notes.md`. Save the notes without a byte-order mark: Windows PowerShell 5's `Set-Content -Encoding UTF8` adds one, and GitHub shows it as a stray character.

What the updater relies on (`Updater.cs`): the latest release, tagged `v<version>`, with an asset named `MHub-<version>.zip` whose SHA-256 matches the digest GitHub lists, holding an `MHub.exe` of that version. It renames the running exe to `MHub.old.exe`, or `MHub.old2.exe` and on when an earlier one is still held, as by another PC that shares the folder through OneDrive. Then it puts the new exe in place and restarts after 2 minutes without input. It checks 1 minute after start, then every 6 hours, and only while automatic updates are on.

## M.O.U.S.9: buttons 6-12 and DPI

The mouse sends all 12 buttons in input report F1 (bits 0-11 of its data) over Bluetooth LE, but Windows' mouse driver passes on only buttons 1-5. Buttons 6-12 are both wheel tilts, Centre, Wing, Precision aim and the thumb wheel both ways. The sensor is fixed at about 990 DPI (the spec; about 915 measured by hand).

Tried and ruled out, so there's no need to try again:

- `RAWMOUSE.ulRawButtons`: always 0.
- The vendor collection (report F2) on its own: silent.
- Vendor GATT service `28F1AD57`: one read/write characteristic, no notifications.
- The HID GATT service from WinRT or Win32: the service won't open (error 31), and the device handle can't read or register (0x80070001).
- Bluetooth HCI ETW tracing: payloads are cut to 11 bytes.
- The original Mad Catz "Toronto" kernel driver: only on third-party sites, matches the USB receiver's ids, and Memory Integrity blocks it.
- A kernel driver of our own: Secure Boot only loads Microsoft-signed ones.
- DPI through the mouse: HID feature 3 (usage FF00:0083) accepts writes and ignores them. Vendor GATT characteristic `61339785` changes feature 3, but not the counts. Precision aim is only a button. Feature 2 (FF00:0082) looks like the battery level.

What works: `MCHubFilter`, a UMDF 2.15 upper filter over Microsoft's HID-over-GATT driver, for `BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&010738_PID&1715`. A user-mode driver loads with a self-signed certificate that the PC trusts; no test mode is needed.

- **Buttons:** when F1's button bits change, the filter completes the vendor collection's next read with `F2 'M' <F1 data>`. `Input.Copied` turns that into signals b6-b12.
- **DPI:** the filter scales X and Y in F1 before Windows sees them, carrying the remainders so slow movement isn't lost. M Hub sends the scale in a vendor output report starting with "MCH", which the filter keeps and never passes to the mouse. The filter forgets it when the mouse reconnects, and `Input` sends it again. `Driver/scaletest.c` tests the scaling; `Driver/build.ps1` runs it.
- **Setup:** `Filter.Elevate` runs `MHub.exe --filter install` as administrator. That trusts `mchub-driver.cer` in the machine's Root and TrustedPublisher stores, installs with `UpdateDriverForPlugAndPlayDevices` (forced, since Windows' own driver is already in place), and removes earlier versions and their certificates. Remove uses `DiUninstallDriver`.
- **Signing:** each package was signed with a new self-signed certificate whose private key was deleted right after signing. A driver change therefore needs a new certificate (`Driver\build.ps1 -Wdk <folder> -Cert <thumbprint>`), a higher `DriverVer` in the inf, the old thumbprint added to `Filter.Retired`, and every user clicking Update in Settings.

## Other things worth knowing

- **Profiles follow the active window, not the pointer**, because shortcuts go to the active window. Hover activation (X-Mouse) is a Windows setting that M Hub reads and changes (`SPI_SETACTIVEWINDOWTRACKING`, its delay, and whether the window comes to the front).
- **Windows' hover activation skips the desktop**, so `Input` activates it once the pointer has rested there for the hover delay. Only the process that gave the last input may change the active window, so an empty mouse input goes first, as PowerToys does.
- **What counts as an app in front:** Explorer counts only for folder windows and the desktop. Start, search, Alt+Tab, the taskbar and similar don't switch profiles (`Native.Shell`, `Native.Folders`). Store apps run inside ApplicationFrameHost, and the real app is its child window.
- **Apps running as administrator** don't receive input from a normal process (UIPI). Settings can restart M Hub as administrator.
- **Remote Desktop** loses Alt unless a shortcut's keys go about 15 ms apart. Each profile can switch that gap off, for games.

## Tools

- `tools/memory.ps1 -Exe <MHub.exe> [-Config <config.json>]` starts a test copy with its own settings folder and reports private memory: in the tray, with the window open, after visiting every page, and minimised.
- `tools/cpu.ps1 -Id <process id> [-Seconds 30]` measures CPU use in exact cycles. Windows' CPU times tick in 15.6 ms steps, which is too coarse for an idle tray app.
- `tools/WsMap.cs` splits a process's private memory by owner: each DLL, and each private allocation by size. Build it with the C# compiler that comes with MSBuild (`Roslyn\csc.exe`).
