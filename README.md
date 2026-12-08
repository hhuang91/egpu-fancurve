# egpu-fancurve

Lightweight fan-curve control for the **Razer Core X V2** eGPU enclosure, without Razer Synapse.
A ~250 KB tray app: no Electron, no services, no cloud. One process reads temperatures,
evaluates your curve and sends the fan speed over USB.

![eGPU Fan Curve window](docs/screenshot.png)

## Features

- Presets **Quiet / Balanced / Performance**, or **Firmware auto** (the enclosure's own control).
- Each preset has a **GPU-temperature** curve and a **chassis-temperature** curve; pick which one drives the fan.
- Drag-to-edit curve editor with the live operating point.
- GPU temperature from NVIDIA NVML (the GPU in the enclosure is picked automatically; selectable).
- Hands the fan back to firmware auto on exit / logoff (configurable); re-applies after sleep or replug (see *Not yet verified*).
- Optional "Start with Windows" (per-user `Run` key, no admin).
- `egpu-fancurve-cli` for status, fixed RPM, firmware auto, or a headless curve loop.

## Switching from Synapse

Synapse also drives this fan, and the two will fight if both run.

1. Quit Razer Synapse from its tray icon.
2. Turn off its autostart: *Settings → Apps → Startup* (or Task Manager → Startup apps) → disable **Razer Synapse**.
3. Start `egpu-fancurve.exe`, pick a preset, tick **Start with Windows**.

Keep Synapse installed if you want Razer's firmware updates for the enclosure; you only need
it running while updating. The app shows a warning while Synapse is running.

## How it works

Determined by studying how Synapse 4 talks to the enclosure, then verified on the device.

- **Transport:** USB `VID 1532 / PID 0F51`, HID interface `MI_00`, feature report id 0.
  Razer's 90-byte protocol: `[0] status, [1] transaction id (0..30), [5] data size,
  [6] command class, [7] command id, [8..87] args, [88] XOR of bytes 2..87`. Response status
  `2` = OK, `1` = busy, `3` = failed, `4` = timeout, `5` = not supported.
- **Commands** (class `0x0D`, fan class id `0`, fan id `6`):

  | Id | Command | Args → reply |
  |---|---|---|
  | `0x01` | Set fan speed | `[0, 6, rpm_hi, rpm_lo]` (size 6) |
  | `0x81` | Get fan speed | `[0, 6]` → `[0, 6, rpm_hi, rpm_lo]` (measured RPM; ramps toward the setpoint) |
  | `0x02` | Set fan mode | `[0, 6, mode]` (size 6); 0 = auto, 1 = manual |
  | `0x82` | Get fan mode | `[0, 6]` → `[0, 6, mode]` |
  | `0x83` | Get fan info | `[6]` → byte 6 = min/100, byte 10 = max/100 (1000–2800 RPM) |
  | `0x85` | Get temperatures | → `[count, °C, ...]` (one chassis sensor) |

- **Device mode** (class `0x00`): `0x04` sets it with `[mode, 0]`, `0x84` reads it → `[mode]`;
  `0` = normal, `3` = driver. The thermal *set* commands (`0x01`, `0x02`) are rejected with status `3`
  in normal mode, even "set fan mode auto"; in normal mode the firmware always runs the fan. The enclosure
  starts in normal mode and can fall back to it (it did after the PC crashed and rebooted), so the app enters
  driver mode whenever it switches the fan to manual, as Synapse does on connect. Leaving driver mode returns the
  fan to firmware auto; that is how the fan is handed back on exit.

- **Curve:** the curve runs on the PC, not in the enclosure. Below the first point it ramps
  from an implicit 1000 RPM at 30 °C (GPU) / 20 °C (chassis); between points it interpolates
  linearly; above the last point it holds. A new RPM is sent only when it changes.
  See `src/EgpuFanCurve.Core/FanCurve.cs` (covered by tests).

## Build

Requires the .NET 10 SDK.

```powershell
dotnet test
dotnet publish src/EgpuFanCurve     -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist
dotnet publish src/EgpuFanCurve.Cli -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist
```

The published exes need the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

`egpu-fancurve.exe --minimized` starts in the tray; `egpu-fancurve.exe --exit` closes a running instance cleanly.

## Files

- Settings: `%APPDATA%\egpu-fancurve\settings.json` (written on first change)
- Log: `%APPDATA%\egpu-fancurve\egpu-fancurve.log`

## Layout

```
src/EgpuFanCurve.Core   device protocol (HID), NVML, curve, settings, control loop
src/EgpuFanCurve        WinForms tray app + curve editor
src/EgpuFanCurve.Cli    egpu-fancurve-cli
tests/                  curve and packet tests
```

## Not yet verified

- Behaviour across sleep/resume and unplug/replug of the enclosure (handled in code: reconnect
  every 3 s and re-apply when the device's mode resets, but not exercised on hardware yet).
- Other enclosure models or firmware versions.

## Disclaimer

This is an independent project. It is not affiliated with, endorsed by, or sponsored by
Razer Inc. Razer, Razer Synapse and Razer Core X are trademarks of Razer Inc., used here only
to describe compatibility. No Razer code or assets are included; the device protocol was
re-implemented from observed behaviour for interoperability. Use at your own risk.

## License

[MIT](LICENSE)
