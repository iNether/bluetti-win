# Power Monitor for Windows: developer notes

What the app does, the download and the supported stations are in the
[top-level README](../README.md). This page is for building and changing it.

The app is the Windows port of
[Bluetti Monitor for macOS](https://github.com/boglab33/bluetti-mac), in C# on
.NET 10 with WinUI 3. The repository holds only the Windows app; the Mac app's
Swift sources, which the C# code was translated from, are in its own repository.
Changes there are ported here by hand. Protocol notes are in
[docs/PROTOCOL.md](../docs/PROTOCOL.md).

## Building

The code holds the protocol core, history, the station monitor (the polling loop
the tray app runs, over Bluetooth or Wi-Fi), a console tool, `bluetti-probe`,
that reads a station once or keeps watching it, the tray app, Power Monitor, and
the other brands' drivers. The Bluetti libraries and `bluetti-probe` keep their
names.

To build the app: install the .NET 10 SDK, then from this folder

```
dotnet test tests/Bluetti.Core.Tests
dotnet run --project src/PowerMonitor
```

A tag such as `win-v0.1.0` (or `win-v0.1.0-ua` on the `ukraine` branch) makes a
draft release with the zips; it stays hidden until it is published on GitHub. The
tag has to match the version in `Directory.Build.props`.

Between releases, every push builds the app on GitHub Actions (workflow
**Windows**): open a run and download `PowerMonitor-<version>-win-x64` under
**Artifacts**.

## Planned outages

What the outages build does is in the [top-level README](../README.md#planned-outages). The code is in `Outages.cs`, `OutageSources.cs`, `OutageSchedule.cs` and
`OutageText.cs` in `Bluetti.Core`, translated from `Outages.swift`,
`OutageSources.swift` and `OutageSchedule.swift`.

## Layout

| Path | What it is |
|---|---|
| `src/Bluetti.Core` | Modbus framing and CRC, register maps, field parsing, readings, history, settings, the station monitor and the Wi-Fi (Modbus TCP) source. No Windows API dependencies; translated from the Mac app's `Sources/BluettiCore` and the Bluetti part of its `StationMonitor.swift`. |
| `src/Bluetti.Ble` | Bluetooth LE through `Windows.Devices.Bluetooth`: scan, the GATT link with the encryption handshake, the link for other brands' drivers, and the Bluetooth source for the monitor. |
| `src/Bluetti.Core/Brands` | Other brands' drivers, translated from the Mac app's `Sources/BluettiCore` (EcoFlow, Anker, FOSSiBOT, ALLPOWERS, DJI, Jackery), and in `Bms/` the battery BMS readers for JBD, Daly and JK: each a protocol state machine without I/O, with the upstream notices in each file. |
| `src/Bluetti.Core/Inverters` | Inverters on the network or a cable, read only: Modbus RTU framing (also over a COM port), the Solarman V5 logger client (TCP 8899), a read-only Modbus TCP client, Zendure's HTTP API, Voltronic's PI30 inquiry commands over a COM port or USB HID, and the register maps for Deye, Sofar, Solis, Victron GX, Huawei SUN2000 and Growatt SPF, behind the same source interface as a station. COM ports use Microsoft's `System.IO.Ports` package. |
| `src/Bluetti.Core/LocalApi` | The local API: a small HTTP server on a plain socket (no URL reservation, so no admin rights), the brand-agnostic JSON and the server-sent events. |
| `src/Bluetti.Core/Mqtt` | Home Assistant over MQTT: a small MQTT 3.1.1 client (with TLS through `SslStream`), the discovery messages and the bridge that keeps the broker up to date. No MQTT library. |
| `src/Bluetti.Core/Strings` | The translations, one JSON file per language: the English text is the key, as in the Mac app's `Localizable.strings`, and `Loc.T("...")` / `Loc.F("... {0}", x)` look it up. A text without an entry shows in English. The tests check that every language has every text the app shows, with the same placeholders. To add a text: write it in English through `Loc.T` or `Loc.F`, then add it to each file. The planned outage texts are in `uk.outages.json` only, as in the Mac app; the other languages show them in English. |
| `src/Bluetti.Core/Data` | Register maps from [bluetti-registers](https://github.com/bluetti-community/bluetti-registers) 0.0.83 (MIT), embedded. No Python, no generator. |
| `src/Bluetti.Probe` | `bluetti-probe.exe`, the console tool. |
| `src/PowerMonitor` | `PowerMonitor.exe`, the tray app (WinUI 3): tray icon, taskbar text, window, chart, settings and the output switches. |
| `src/Launcher` | The `PowerMonitor.exe` at the top of the download: a small native launcher that starts `Resource\PowerMonitor.exe`, so the download holds just that `.exe` and the `Resource` folder. |
| `tests/Bluetti.Core.Tests` | The Swift `ProtocolTests` vectors, Modbus TCP against a fake station, a check of the JSON maps against the Mac app's `Devices.swift` (a copy in `Spec/`), and the monitor (polling, backoff, reconnects, switching) against a fake source and a fake clock, and the inverter code against a fake register bus, a fake Solarman logger, a local Modbus TCP socket and a fake HTTP answer, and the battery BMS readers against built frames and a JK frame from the reference, and the cabled inverters against a scripted serial port, and the local API on a free port of the test machine, with its outage schedule, and the MQTT bridge against a fake broker. |

## Getting bluetti-probe

Each push builds it on GitHub Actions (workflow **Windows**). Open the run, scroll
to **Artifacts** and download `bluetti-probe-win-x64` (or `-win-arm64` on an ARM
PC). It isn't part of the release zips. It is one self-contained `.exe`; nothing to install. It is not signed yet,
so Windows SmartScreen may warn: **More info**, then **Run anyway**.

To build it yourself: install the .NET 10 SDK, then from this folder

```
dotnet test tests/Bluetti.Core.Tests
dotnet run --project src/Bluetti.Probe -- scan
```

## Using bluetti-probe

Run it from a terminal (Windows Terminal or PowerShell) in the folder with the exe.
It only reads; it never switches anything on the station. The one exception is
`packs`, which selects each battery pack in turn, as tapping a pack in the
BLUETTI app does, and then selects the pack that was selected before.

Close the BLUETTI phone app (or turn off Bluetooth on the phone) first: the
station accepts one Bluetooth connection at a time. Do not pair the station in
Windows Settings; the probe needs no pairing.

```
.\bluetti-probe.exe scan
.\bluetti-probe.exe read --all --count 3
.\bluetti-probe.exe packs
.\bluetti-probe.exe tcp <station IP> --all
.\bluetti-probe.exe watch
.\bluetti-probe.exe watch <station IP>
```

- `scan` lists the stations in range for 10 seconds.
- `read` connects over Bluetooth to the strongest station it finds (or
  `--address AA:BB:CC:DD:EE:FF`, `--name AC300...`), prints a reading, and with
  `--all` every other register in the station's map. `--trace` prints every
  frame. `--count 3` takes three readings 3 seconds apart.
- `packs` (AC300 and AC500, Bluetooth only) finds the attached battery packs.
  It selects slots 1 to 6 one at a time (register 3006), reads each slot's
  status, voltage and charge (registers 91 to 99), counts the slots that show a
  pack voltage, and prints a reading with that battery size. About half a minute.
- `tcp` reads over Wi-Fi with Modbus TCP (turn it on first on the station's
  web page: Settings, Modbus TCP, Enable, port 502). Unit id 1, one connection,
  one register per request, about 3 requests a second.
- `watch` runs the station monitor, the same loop the tray app runs, and
  prints one line per reading until Ctrl+C (or `--minutes N`): battery, power
  in and out, grid voltage, the 5-minute power average, the time until empty
  (or full) from that average, and what the taskbar text shows. Without an
  IP address it uses Bluetooth every 3 seconds; with one, Wi-Fi every 15
  seconds (the floor; `--interval` can only make it slower). It reconnects
  after the station goes out of range, waits longer after each failed reading
  (up to 6 periods), and with `--per-reading` connects for each reading instead
  of staying connected. It only reads.

`read` handles stations that encrypt their Bluetooth traffic (the AC500 and
newer models) as the Mac app does: it answers the station's key exchange with
the keys bluetti-bt-lib found in BLUETTI's apps, then encrypts every request.
Over an encrypted link the probe only reads, as the Mac app does, apart from
the pack selection in `packs`.

The AC300 and AC500 have no battery of their own, and they don't report how
many are attached (the AC500 always reports 6 packs, in every app). `read` and
`tcp` assume one B300 or B300S pack (3072 Wh); pass `--packs N` for more, or
run `packs` to find out over Bluetooth (it saves the count for `watch`). Over Wi-Fi the AC500 has no pack
registers, so `packs` needs Bluetooth.

To save the output to a file: `.\bluetti-probe.exe read --all > probe-ble.txt`.

### Files

`watch`, `packs` and the tray app keep their files in
`%LOCALAPPDATA%\PowerMonitor`. Earlier builds used
`%LOCALAPPDATA%\PowerStationMonitor`, `ChargingStationMonitor` or `BluettiMonitor`; the
first start of a newer build copies `settings.json` and `history.json` from the
newest of those when the new folder lacks them,
and leaves the old folder in place:

- `settings.json`: the Bluetooth station that `watch` found, so the next start
  connects without a scan, and the pack count that `packs` found, by serial
  number, so `watch` over Wi-Fi (which cannot count packs) uses it too.
- `history.csv`: one-minute averages for the tray app's chart, one line each
  (time, power in, power out, battery). Each save adds the new minutes to the
  end; the file is rewritten only for another station or once it holds a day
  of minutes the app no longer keeps. Earlier builds' `history.json` is read
  once and replaced by it.
- `connection.log` and `taskbar.log`: only while **Debug log** is on in Settings.
- `control.log`: each switch of the AC or DC output, from the window, the local API or Home Assistant, with who asked and when. Kept under 256 KB (the older half moves to `control.old.log`).

Delete the folder to start over.

## Register maps

The maps come from bluetti-registers instead of the Mac app's `Devices.swift`
(a copy is in `tests/Bluetti.Core.Tests/Spec`).
`RegisterMapTests` compares the two for every field the app shows; where
bluetti-registers 0.0.83 differs, `RegisterMaps.Overrides` corrects it (the AC200
family's DC switch and grid voltage, the grid voltage scale) and the test lists
the gaps that remain (none for the AC300). See `src/Bluetti.Core/Data/README.md`
to update them.

Two values are decoded differently over Bluetooth and Modbus TCP, following
bluetti-bt-lib and bluetti-modbus respectively: text fields (`string` and
`string_swapped` swap their meaning), and version numbers.

## Licence

GPL-2.0-or-later, like the Mac app. The register maps are MIT
(`src/Bluetti.Core/Data/LICENSE-bluetti-registers.txt`).
