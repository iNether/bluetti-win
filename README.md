# Power Monitor for Windows

See your power station from the Windows taskbar: how full the battery is, how much
power comes in and goes out, and how long until it is full or empty. Power Monitor
talks to the station directly, over Bluetooth or, for Bluetti stations that offer
it, over Wi-Fi on your own network. No cloud, no account. Windows 11 only.

**[Download the latest release](https://github.com/iNether/PowerMonitor-win/releases)** ·
[What it does](#what-it-does) · [Planned outages](#planned-outages) · [Stations](#stations) · [Wi-Fi](#wi-fi) · [Inverters](#inverters) · [Local API](#local-api) · [Home Assistant](#home-assistant) · [Other versions](#other-versions)

🇺🇦 This is the `ukraine` branch, the outages build: it adds the
[planned outage schedules](#planned-outages) (графік погодинних відключень) of
Ukraine's grid operators, with a battery forecast. Its downloads end in `-ua`.

Unofficial, not affiliated with BLUETTI or the other makers.

## Download

Get the newest zip from [Releases](https://github.com/iNether/PowerMonitor-win/releases):

- `PowerMonitor-<version>-win-x64.zip` for most PCs, `-win-arm64.zip` for ARM PCs.
- The outages build ends in `-ua` (`PowerMonitor-<version>-ua-win-x64.zip`).

Unzip it anywhere (Documents, for example) and run `PowerMonitor.exe` in the
`PowerMonitor` folder. Keep the `Resource` folder beside it: it holds the app
itself. Nothing is installed; delete the folder to remove the app. The app isn't
signed yet, so SmartScreen asks once: **More info**, then **Run anyway**.

The app needs the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
(x64 or Arm64, like the zip). If it isn't on the PC, Windows says so when the app
starts and its **Yes** button opens the download page. The Windows App SDK comes
with the app.

Close the station's phone app first (or turn off Bluetooth on the phone): most
stations accept one Bluetooth connection at a time. Don't pair the station in
Windows Settings; the app needs no pairing.

## What it does

- **Taskbar:** battery level, time left and power in or out as a line of text
  beside the weather or the tray icons, plus a tray icon. The grid voltage shows
  there while charging, yellow or red outside the limits set in Settings.
- **Window** (click the tray icon or the text): the battery ring, power in and
  out, time until empty or full from the last 5 minutes, the AC and DC output
  switches, and the station's name or model. The time until empty counts the
  inverter's losses: 90% efficiency by default, BLUETTI's figure for the AC500,
  changeable in Settings. The icon in the top-left corner opens this repository.
  The window can be detached from the taskbar.
- **Chart:** power and battery over the last 15 minutes, hour or 24 hours. Its
  top is the station's capacity (the AC300 and AC500 with the packs set in
  Settings), or a top you choose with **Fit graph: Custom**. With
  **Gather Data (Local)** off there is no chart and nothing is recorded;
  **Show chart** off hides the chart and keeps recording.
- **Outputs:** the AC and DC switches send a command only when you flip them,
  and ask first when you turn off an output that is powering something.
- **Settings:** the station and how to connect, update interval, battery packs
  (AC300 and AC500), a name for the station, inverter efficiency, taskbar
  options, grid voltage limits, chart and history options, Start with Windows,
  language.
- **Languages:** English, Українська, Deutsch, Français, Español, Italiano,
  Polski, Português (Brasil), 日本語 and 简体中文. It follows the Windows display
  language, or the one picked in Settings (the app restarts to switch). The
  planned outage texts are in Ukrainian and English.
- Light and dark mode follow Windows.

Settings and history are kept in `%LOCALAPPDATA%\PowerMonitor`. For reporting a
problem, turn on **Debug log** in Settings: it writes `connection.log` and
`taskbar.log` there (serial numbers and Bluetooth addresses hidden). It's off by
default.

## Planned outages

This branch, `ukraine`, is the outages build (downloads ending in `-ua`). Like the
Mac app's Ukrainian release, it adds the hourly outage schedules (ГПВ) of
Ukraine's grid operators. In Settings, under Planned outages, turn on the
schedule, pick the region (Dnipro, DTEK, to start with) and queue, or use **Find by address**. With
**Keep my address to update the queue** on, the app checks the address's queue
again every few hours (off by default; turning it off forgets the address). The
app downloads today and tomorrow every 15 minutes from the same sources as the
Mac app (YASNO, Poltavaoblenergo, Mykolaivoblenergo, and the OE_OUTAGE_DATA and
outage-data-ua mirrors for the other regions), and nothing while outages are off.

- **Window:** today's and tomorrow's schedule as bars (the default) or a 24-hour ring, with a
  list of the whole day underneath, and whether the battery lasts through the
  current or next outage. Hover over today's schedule to see, as a blue band, how
  long the battery would last if the grid went off now, from the last 5 seconds
  of output. The schedule colours (power on, outage, possible outage) can be
  changed in Settings.
- **Countdown:** the time to the next outage, or to the planned end of the
  current one, in the window, the tray tooltip and the taskbar text, with a bolt
  icon before it (crossed out while counting to an outage). During an outage it
  turns orange when the grid comes back before the end, and red once the end has
  passed and the grid is still off, with no sign either way.
- **Outage-only mode:** turn off **Power station** in Settings to use the app
  without a station: the taskbar shows just the bolt and the countdown, and the
  window just the schedule.

The planned end is where the operator's table ends the outage; the half hour
after it, while the grid is switched back, already counts as past it. Over
Bluetooth the grid voltage says whether the grid is off. Over Wi-Fi the AC300 and
AC500 don't send it, so no power coming in from the grid during the scheduled
outage, and after it until power comes in again, counts as the grid being off.

## Stations

**Bluetti** stations are the main goal, read over Bluetooth with the register maps
of [bluetti-registers](https://github.com/bluetti-community/bluetti-registers),
including the stations that encrypt their Bluetooth link (the AC500 and newer).
It has been used on an AC500 with a B300 pack. The AC300 and AC500 don't report
their packs: set the number in Settings.

**Other brands, experimental:** EcoFlow, Anker SOLIX, FOSSiBOT (SYDPOWER,
AFERIY), ALLPOWERS, DJI Power and Jackery, over Bluetooth. The drivers are ported
from the Mac app with its tests, but not yet tried on real stations. A scan tries
Bluetti first. EcoFlow needs the account's user ID (Settings can sign in once to
find it; the password is sent to EcoFlow once and not kept), DJI the pair key
from the DJI Home app, and some Jackery stations a Bluetooth key. Reports from
owners (works or not, with the model) are welcome.

**Battery BMS boards, experimental and read only:** JBD (the xiaoxiang app's
boards), Daly (names starting with DL-) and JK (JK-B and JK_PB boards), over
Bluetooth. The app shows the battery level, whether it is charging or
discharging and at what power, the pack's voltage and current, and the time to
full or empty from the pack's capacity. It never changes the BMS's settings and has
no switches for it. A scan finds them by their Bluetooth name. Not supported yet:
JBD boards with a password, Daly's newer boards that speak the P81 protocol, and
JK's older JK-B boards with firmware below 10 (the JK04 protocol).

## Wi-Fi

Over Wi-Fi the app reads Bluetti stations that have **Modbus TCP**: turn it on in
the station's web page (Settings, Modbus TCP, Enable, port 502), then in the
app's Settings choose **Connect over: Wi-Fi** and enter the station's IP address.
Readings come every 15 seconds at the fastest. The AC300 and AC500 don't send
the grid voltage or the DC output power over Wi-Fi.

The other brands have no way to read them on the local network: their Wi-Fi goes
through the maker's cloud and needs your account there. Power Monitor reads them
over Bluetooth only, so it keeps working without the internet and without an
account.

## Inverters

**Home inverters, experimental and read only.** Power Monitor can read some home
inverters and battery systems on your own network or on a cable, without their
cloud. In Settings choose **Connect over: Inverter on the network or a cable**,
pick the inverter and enter its IP address, or for one on a cable its COM port. The app shows the battery level, solar, grid (buying or
selling) and home power, the battery's charge or discharge power and, where the
inverter sends it, the grid voltage. Readings come every 10 seconds at the
fastest. The app never changes the inverter's settings and has no switches for it.
None of these has been tried on a real inverter yet: reports from owners are
welcome.

| Inverter | How it connects | What to set up first |
|---|---|---|
| Deye SUN hybrids with a battery (single-phase SG01LP1, three-phase SG04LP3 and SG01HP3) | Solarman Wi-Fi stick, port 8899 | Enter the logger serial number from the sticker on the stick (it is also on the stick's own web page). The model is found by itself, or pick single-phase or three-phase. |
| Sofar HYD-EP and HYD-KTL hybrids (G3) | Solarman Wi-Fi stick, port 8899 | The logger serial number, as for Deye. |
| Solis RHI hybrids | A Solarman-made Wi-Fi stick, port 8899 | The logger serial number. Solis's newer S3 sticks don't answer on the home network. |
| Victron GX devices (Cerbo GX, Venus GX, Ekrano) | Modbus TCP, port 502 | Turn on Modbus TCP on the GX: Settings, Services, Modbus TCP. |
| Huawei SUN2000 with a LUNA2000 battery | Modbus TCP through the SDongle, port 502 or 6607 | Turn on the SDongle's Modbus TCP access in the FusionSolar app. Both ports are tried. |
| Zendure SolarFlow 800, 1600 AC+, 2400 AC | Zendure's local HTTP API, port 80 | Turn on the local API by adding HEMS in the Zendure app. |
| Voltronic-made off-grid inverters (Axpert, MUST, EASun, MPP Solar) with the PI30 protocol | The RS232 cable or a USB-to-serial adapter (a COM port, 2400 baud), or the inverter's own USB port | For a COM port, enter it (Settings lists the ports Windows sees). On USB nothing is entered: the app finds the inverter by itself, with no driver. Models with the PI16, PI17 or PI18 protocol aren't read yet. |
| Growatt SPF off-grid inverters | A USB cable or an RS485 adapter on the inverter's port (a COM port, 9600 baud, Modbus RTU) | Enter the COM port. Growatt's ShineWiFi stick talks only to Growatt's cloud, so a cable is the only local way. |

The time to full or empty comes from the battery's own power and size where the
inverter sends its size (Deye, Huawei), and from the device's own estimate where
it has one (Victron and Zendure, while discharging). Sofar, Solis, Voltronic and
Growatt don't send the battery's size, so they show no time estimate. Voltronic
inverters send the grid's voltage but not its power. String inverters and
microinverters, which have no battery, are not supported.

## Local API

**For other apps and scripts.** Power Monitor can answer with what it reads, as
JSON over HTTP, so a script, a dashboard or another app can use it without
talking to the station itself. Every brand gives the same shape: a Bluetti
station, a Deye inverter and a JK battery all read alike. It is off by default
and only reads, unless you also allow remote control (below).

Turn it on in Settings, under **Other apps**. It answers on port 8765 (you can
change it) and only to apps on the same PC. With **Answer on the home network**
on, other devices can reach it too, but then every request needs the token
that Settings shows, and Windows may ask whether to let Power Monitor through
the firewall. **New token** makes a new one; apps with the old one stop working.

Send the token as a header, `Authorization: Bearer <token>`, or for a browser's
event stream as `?token=<token>` at the end of the address. On the same PC no
token is needed, but the address has to use `localhost` or `127.0.0.1`.

```
curl http://localhost:8765/api/v1/status
curl -H "Authorization: Bearer <token>" http://my-pc:8765/api/v1/status
```

| Address | What it gives |
|---|---|
| `/api/v1/status` | What the station reads now (below). |
| `/api/v1/history?minutes=60` | The kept readings of the last 1 to 1440 minutes, oldest first: `time`, `inputWatts`, `outputWatts`, `percent`. Empty while **Gather Data (Local)** is off, which `gathering` says. |
| `/api/v1/events` | [Server-sent events](https://developer.mozilla.org/docs/Web/API/Server-sent_events): the status now and again on each new reading, as `event: status`. |
| `/api/v1/outages` | The outages build only, while planned outages are on in Settings: the region, the queue, the operator's notice, the outages that haven't ended (`start`, `end`, `latestEnd` for the end of a possible extension, `now`, and `maybe` for one that is only possible) and each published day's 48 half hours as `on`, `off` or `maybe` (null where the day isn't published for the queue yet). |
| `/api/v1/outputs/ac`, `/api/v1/outputs/dc` | `POST` with `{"on": true}` or `{"on": false}` switches the output, with **Allow remote control** on. See [Remote control](#remote-control). |
| `/api/v1` | The list of addresses. |

`/api/v1/status` looks like this:

```json
{
  "schema": 1,
  "time": "2026-12-18T14:00:05+02:00",
  "connected": true,
  "problem": null,
  "updated": "2026-12-18T14:00:03+02:00",
  "device": { "brand": "BLUETTI", "model": "AC180", "name": "Kitchen", "kind": "station" },
  "battery": { "percent": 82, "watts": -120, "volts": null, "amps": null, "capacityWh": 1152,
               "estimate": "toEmpty", "estimateMinutes": 480 },
  "input": { "acWatts": 0, "dcWatts": 0, "totalWatts": 0 },
  "output": { "acWatts": 120, "dcWatts": null, "totalWatts": 120 },
  "grid": { "watts": null, "volts": null },
  "outputs": { "ac": { "on": true, "switchable": true }, "dc": { "on": null, "switchable": true } }
}
```

- A value the device doesn't send is `null`, never 0. Watts are positive in
  and out; `battery.watts` is positive while charging and `grid.watts` positive
  while buying from the grid.
- `connected` is false while the app can't reach the device, with the reason in
  `problem`; the other values are then the last ones read, from `updated`.
- `device.kind` is `station`, `inverter` or `battery`. `name` is the one set in
  Settings. The serial number is not given out.
- `estimate` is `toFull`, `toEmpty`, `charged` or null, with `estimateMinutes`,
  the same time the window shows.
- `remoteControl` says whether **Allow remote control** is on.
- `schema` changes only if a field changes meaning or goes away; new fields may
  be added without a change.

## Home Assistant

**Over MQTT.** Power Monitor can send what it reads to an MQTT broker,
such as Home Assistant's Mosquitto add-on, and Home Assistant then finds the
station by itself through MQTT discovery: one device per station, with a sensor
for each value the station sends. It is off by default and only reads, unless
you also allow remote control (below).

Turn it on in Settings, under **Other apps**: enter the broker's address and
port (1883, or 8883 with **Encrypt with TLS**) and, if the broker asks for one,
a user name and password. The password is kept encrypted for your Windows user
and is never written to a log. With TLS the broker needs a certificate that
Windows trusts.

- **Sensors:** battery level, battery power, voltage and current, capacity, time
  to full and time to empty, AC, DC and total input and output, and grid power
  and voltage, each only once the station sends it. AC and DC outputs show as on
  or off, or as switches with **Allow remote control** on.
- **Availability:** the sensors show as unavailable while Power Monitor is closed
  or can't reach the station.
- **Topics:** the state is the local API's status JSON on
  `powermonitor/<device>/state`, retained, and discovery uses the
  `homeassistant/` prefix. `powermonitor/<id>/availability` says `online` or
  `offline`.
- **Outages build:** a second device, **Planned outages**, with whether the grid
  is planned off now, when the next outage starts and when the current one ends,
  and the queue.

Names are in English, as Home Assistant's own are; you can rename them there.

## Remote control

**Switching AC and DC from other apps and Home Assistant.** With **Allow remote
control** on in Settings (off by default), the local API and Home Assistant can
switch the AC and DC outputs on and off, on stations where Power Monitor's own
switches work. Turning an output off cuts power to whatever is plugged in, and
nothing asks first, so only turn this on if you trust everything that can
reach it.

- **Local API:** `POST /api/v1/outputs/ac` or `/api/v1/outputs/dc` with
  `Content-Type: application/json` and `{"on": false}`. It always needs the
  token in the `Authorization: Bearer` header, also on the same PC. The answer
  says whether the station confirmed it and what it reports now.
- **Home Assistant:** the AC and DC outputs become switches. Their state is what
  the station reports, not what was asked. Home Assistant sends `ON` or `OFF` to
  `powermonitor/<device>/ac/set` and `.../dc/set`; anyone who can publish there
  on your broker can switch the station, so give the broker a password. A
  command the broker kept from before (retained) is ignored.
- **Log:** every switch, from the window, an app or Home Assistant, is written to
  `control.log` in the settings folder with who asked and when.

```
curl -X POST -H "Authorization: Bearer <token>" -H "Content-Type: application/json" \
     -d '{"on": false}' http://localhost:8765/api/v1/outputs/dc
```

## Other versions

Power Monitor is the Windows port of
[Bluetti Monitor for macOS](https://github.com/boglab33/bluetti-mac) by boglab33,
in C# on .NET 10 with WinUI 3. This repository holds only the Windows app. For
other systems:

- **macOS:** [Bluetti Monitor for macOS](https://github.com/boglab33/bluetti-mac),
  in the menu bar; its Ukrainian build with the outage schedules comes from its
  [`ukraine`](https://github.com/boglab33/bluetti-mac/tree/ukraine) branch.
- **Linux (GNOME):** [the GNOME Shell extension](https://github.com/boglab33/bluetti-gnome).

Building, the layout of `windows/`, the `bluetti-probe` console tool and the
register maps are described in [windows/README.md](windows/README.md), and the
station protocol in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## License

GPL-2.0-or-later, like the Mac app. The register maps come from
[bluetti-registers](https://github.com/bluetti-community/bluetti-registers) (MIT).
The BLE encryption is ported, through the Mac app, from bluetti-bt-lib and
bluetti_mqtt (both MIT).

The Solarman frame follows [pysolarmanv5](https://github.com/jmccrohan/pysolarmanv5)
(MIT). The Deye, Sofar and Solis register addresses follow the makers' Modbus
documents as [ha-solarman](https://github.com/davidrapan/ha-solarman) gives them
(Apache-2.0). Victron's come from Victron's own Modbus TCP register list, Huawei's
from Huawei's Modbus interface definitions (checked against
[huawei-solar-lib](https://github.com/wlcrs/huawei-solar-lib); only addresses, no
code), and Zendure's from [zenSDK](https://github.com/Zendure/zenSDK).
The JBD, Daly and JK protocols follow syssi's
[esphome-jbd-bms](https://github.com/syssi/esphome-jbd-bms),
[esphome-daly-bms](https://github.com/syssi/esphome-daly-bms) and
[esphome-jk-bms](https://github.com/syssi/esphome-jk-bms) (Apache-2.0; only the
protocol, no code). The Voltronic PI30 commands follow
[mpp-solar](https://github.com/jblance/mpp-solar) (MIT; only the protocol, no
code), and the Growatt SPF registers Growatt's own SPF5000 Modbus RTU document.

Other brands' protocols are ported from the Mac app, which builds on
reverse-engineering work by others (notices in each file):
EcoFlow from [ha-ef-ble](https://github.com/rabits/ha-ef-ble) (Apache-2.0) and
[ecoflow-bluetooth](https://github.com/arselzer/ecoflow-bluetooth) (MIT); Anker from
[SolixBLE](https://github.com/flip-dots/SolixBLE) and [anker-solix-ble](https://github.com/northmendo/anker-solix-ble) (MIT);
FOSSiBOT from [brightems_ble](https://github.com/aogden24-byte/brightems_ble) (MIT), checked against
[ESP-FBot](https://github.com/Ylianst/ESP-FBot); ALLPOWERS from
[home-assistant-allpowers-ble](https://github.com/dedalodaelus/home-assistant-allpowers-ble) and
[allpowers-ble](https://github.com/madninjaskillz/allpowers-ble) (MIT); DJI from
[ha-dji-power-ble](https://github.com/zuyan9/ha-dji-power-ble) (0BSD); Jackery from
[jackerymon](https://github.com/charlieh0tel/jackerymon) (MIT or Apache-2.0) and
[private_jack](https://github.com/porcupin26/private_jack) (MIT).
