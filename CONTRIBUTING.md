# Adding a Mad Catz device

MC Hub reads every device from a folder in [`Devices`](Devices). A device needs no C# code: one `device.json` and one drawing per view. [`Devices/MOUS9`](Devices/MOUS9) is a complete example.

```
Devices/
  MOUS9/
    device.json   what the device is and which controls it has
    top.svg       one drawing per view
    side.svg
```

The folder name is the device's id. Settings store it, so use letters and digits only (`RAT8`, `MMO7`) and never rename it after a release.

## 1. Find the device's ids

Connect the device and run this in PowerShell:

```powershell
Get-PnpDevice -PresentOnly | Where-Object InstanceId -match '0738' | Select-Object Class, FriendlyName, InstanceId
```

`0738` is the Mad Catz vendor id. Older Saitek and Cyborg devices may use `06A3`. The product id is the 4 hex digits after `PID_` (USB) or `PID&` (Bluetooth), for example `1715` in `...VID&010738_PID&1715...`. Device Manager shows the same under the device's **Details > Hardware Ids**.

## 2. Try it without building

1. Download `MCHub.exe` from the latest release and put it in a folder of its own.
2. Next to it, create `Devices\<YOURID>\` and copy `device.json`, `top.svg` and `side.svg` from `Devices/MOUS9` into it.
3. Edit them as described below, then start `MCHub.exe`. Exit it from the icon next to the clock and start it again after each change.

A folder next to `MCHub.exe` adds a device, or replaces the built-in one with the same name. **Settings > Device** picks the device to show. A device file with a mistake is left out, and the same page lists what is wrong with it.

## 3. device.json

```json
{
  "name": "M.O.U.S.9",
  "notes": "Anything worth knowing. MC Hub ignores it.",
  "vendorId": "0738",
  "productIds": ["1715"],
  "bluetoothName": "M.O.U.S",
  "vendorChannel": "col02",
  "buttons": ["Left", "Right", "Middle", "Back", "Forward", "Wing", "Centre", "Precision", "ThumbRight", "ThumbLeft", "TiltLeft", "TiltRight"],
  "controls": [
    { "id": "Left" },
    { "id": "Wing", "name": "Wing button" },
    { "id": "ThumbLeft", "name": "Thumb wheel left", "icon": "left", "turns": true }
  ],
  "views": [
    {
      "name": "Top",
      "art": "top.svg",
      "labelOverlap": 60,
      "labels": [
        { "title": "Left click", "side": "left", "controls": ["Left"] },
        { "title": "Scroll wheel", "side": "right", "pin": "TiltRight", "controls": ["WheelUp", "Middle", "WheelDown", "TiltLeft", "TiltRight"] }
      ]
    }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `name` | Shown in the app, such as `R.A.T. 8+`. |
| `vendorId` | 4 hex digits. Leave it out for `0738`. |
| `productIds` | Every product id the device uses, for example a wired and a wireless one. MC Hub listens only to a device that has one of these ids. |
| `bluetoothName` | Part of the name Windows shows for a Bluetooth device. Used for the connection dot and battery level. Leave it out for USB devices. |
| `vendorChannel` | Part of the HID path of the device's own report channel (such as `col02`), for buttons that Windows does not report as mouse buttons. Leave it out if there is none. |
| `buttons` | Which control each HID button is, in order: the first is button 1 (`b1`), the second `b2`, and so on. Use `""` for a number the device doesn't use. Importing `.pr0` profiles from the old Mad Catz software uses the same order. |
| `controls` | Everything that can be assigned. The order is the order of **Button check**. |
| `controls[].id` | A name without spaces. Use a standard id below where the part is the same, so profiles carry over between devices. |
| `controls[].name` | Shown in the app. Standard ids have one already. |
| `controls[].icon` | Arrow in multi-control labels: `up`, `down`, `left`, `right` or `click` (the default). |
| `controls[].turns` | `true` for wheel directions: Button check asks for "one notch" instead of a press. |
| `views` | One entry per drawing. The first view is shown first. Several views get tiles under the drawing. |
| `views[].labelOverlap` | How far, in drawing units, the labels on the left may reach into the drawing's box where the device is narrower. Usually `0`. |
| `labels` | One label per physical part. Every control needs exactly one label in one of the views. |
| `labels[].side` | `left` or `right` of the drawing. |
| `labels[].pin` | The control whose `data-pin` the label's line ends at. Defaults to the first control. |
| `labels[].controls` | One control, or several shown as rows (a wheel with up, click and down). |

Standard ids, with the names they get: `Left` (Left click), `Right` (Right click), `Middle` (Wheel click), `WheelUp`, `WheelDown`, `TiltLeft`, `TiltRight` (wheel directions), `Back`, `Forward`. Add anything else as your own id, such as `Sniper`, `Mode` or `ThumbUp`.

### Signals

MC Hub recognises a press by its signal:

- `b1` to `b32`: mouse buttons as Windows reports them. Without the Mad Catz driver, Windows may only pass on the first five.
- `w+`, `w-`, `hw-`, `hw+`: wheel up, down, left and right. They go to `WheelUp`, `WheelDown`, `TiltLeft` and `TiltRight` if the device has them.
- `v<byte>.<bit>`: a bit in a report on the vendor channel.

`buttons` gives the starting point. **Button check** in the app then asks for each control in turn and records what really arrives. It saves the result in `button-check.json` next to `MCHub.exe`. If a press shows up as another button number, fix the order in `buttons` so it works without the check.

## 4. Drawings

The app draws a small part of SVG itself, so a drawing has to stick to that part. Export from your editor as plain SVG, then tidy it by hand:

- `<svg>` needs a `viewBox`. Add `data-turn="90"` to stand a drawing that you made lying down upright.
- Only `<path>` and `<circle>` directly inside `<svg>` are drawn. Groups (`<g>`), `transform`, `<rect>`, `<ellipse>`, `<text>` and images are left out. Settings lists what was left out.
- Fill and stroke: a colour such as `#2A2A2A`, `none`, or `url(#id)` of a `<linearGradient>` in `<defs>`. Gradient coordinates are fractions of the shape (0 to 1), with `stop-color` and `stop-opacity`. Also supported: `stroke-width` and `opacity`.
- `class="e1"` adds a small shadow, `class="e2"` a larger one.
- `data-control="Id"` makes a shape clickable for that control. Several shapes can share one id. For a part that should be clickable in halves, put invisible shapes (`fill="#00000000"`) on top.
- `data-pin="x,y"`, on a shape with `data-control`, marks where the line of a label ends. Every label's `pin` control needs one.

Keep to the look of the existing drawings: a dark device on a black background, lit from above, with silver or light grey buttons. Copy their gradients to start with.

## 5. Build and test

You need Windows and the Visual Studio Build Tools with MSBuild and the .NET Framework 4.7.2 targeting pack.

```powershell
.\build.ps1 -Test
```

This builds `bin\MCHub.exe`, which includes every folder in `Devices`, and runs the self-test. The self-test loads every device and compares its drawings with its `device.json`. It also simulates input, so let it run without touching the mouse or keyboard, at an unlocked PC.

## 6. Open a pull request

Include:

- the new `Devices/<YOURID>` folder
- a screenshot of each view in MC Hub
- what **Button check** reported: which controls work, and which send nothing without the Mad Catz driver

If something your device needs can't be described in `device.json`, open an issue first and describe the device.
