# AVCoders.Display

Display, projector and LED-wall drivers for the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Built on `AVCoders.Core`. Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.Display
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.Display). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## Drivers

- `PjLink`
- `SamsungMdc`
- `SonySerialControl`, `SonySimpleIpControl`, `SonyRest`
- `NecUhdExternalControl`
- `PhilipsSICP`
- `LGCommercial`
- `CecDisplay`
- `NovaStarH5`
- `ColorlightDeviceControlProtocolClassB`
- `BarcoPulse`

## Usage

Wire a driver to a transport (from `AVCoders.CommunicationClients`) and subscribe to its state-change events:

```csharp
var comms   = new AvCodersTcpClient("192.168.1.50", 4352, "Projector", CommandStringFormat.Ascii);
var display = new PjLink(comms, "Projector", defaultInput);

display.OnPowerStateChanged += state => Console.WriteLine($"Power: {state}");
display.PowerOn();
```

`PjLink` discovers the projector's inputs from `INST`/`INNM` on class-2 projectors and rebuilds `SupportedInputs` (raising `OnSupportedInputsChanged`) once the first complete name pass lands. Until then the constructor map applies (default `31→Hdmi1`, `32→Hdmi2`, ...), so pass an explicit `inputMap` when the projector's HDMI codes differ (e.g. Epson uses 32/33/36) and the input must be right from the very first command.

`CecDisplay` follows each power poll with Give Physical Address, Give OSD Name, Give Device Vendor ID and Get CEC Version, for whichever the TV hasn't answered yet, and shows the answers as Details. Each request waits 500 ms after the power poll or the request before it, then goes out only when no command is waiting. The wait doesn't hold up commands, so power, input and key commands always go out first. A connection change drops any requests still waiting. A Feature Abort for unrecognised opcode (0x00), cannot provide source (0x02) or invalid operand (0x03) shows `Not supported: <frame>` and stops that request. Any other reason counts as no answer, including not in correct mode to respond (0x01) and refused (0x04), which HDMI 1.3a uses for a passing state (CEC 13.8.2, page CEC-35; CEC 12.3, page CEC-21, suggests retrying). The reason codes are in HDMI 1.3a, CEC Table 26 (page CEC-79), where 0x05 and above are reserved. After 3 polls with no real answer to Give Physical Address or Give Device Vendor ID, it raises a Minor read issue and asks again every 10th poll. The driver asks from the unregistered address 15, which a TV may ignore unless the reply is broadcast (CEC 12.2, page CEC-20). Set OSD Name and CEC Version are directed replies, so after 3 polls with no answer to those it raises no issue, shows `No answer (the TV may ignore requests from address 15): <last reply>` as the Detail, and keeps asking every 10th poll. A Feature Abort for the power poll (Give Device Power Status, 0x8F) sets communication to `Okay` and raises nothing; it's logged at Debug.

`SamsungMdc` and `LGCommercial` read their identity and health Details while the display is Off, in the same poll as the power poll. Samsung sends them straight after the power poll, judging power from the previous poll's reply; while On it polls input, volume and mute, then reads the model number (`0x10`) after the mute poll until it's answered (see [Remote keys](#remote-keys)). LG polls power, input, volume and mute every poll whatever the power state, and sends the reads after the mute poll while Off. Which reads need the display On is fixed in code from the protocol manuals, and a read the manual says nothing about is read while Off. Until a read has run, its Detail shows `Not read yet: read while the display is off`, or `Not read yet` for the Samsung model number's Panel Type, Model Code and TV Tuner. Identity reads go out on each Off poll until answered, at most 5 a poll on Samsung, and health reads on the first Off poll and every 5th after. A NAK (Samsung) or NG (LG) shows `Not supported: <raw reply>` and stops that read until the display reconnects; 3 missed or unreadable replies in a row raise a Minor read issue, and the first good reply resolves it.

Both drivers track their reads with `SentCommandTracker` and match each reply to the read it answers: Samsung by command byte, and sub-command where the read has one, LG by reply character. A read reply, NAK or NG that no read of ours is waiting for, such as another controller's, is logged at Debug and counts neither for nor against a read. Power, input, volume and mute replies still update the state whoever asked, except a Samsung power or input reply while a newer command or poll of ours with that command byte is still waiting (see [Rejected commands](#rejected-commands)). When LG reconnects it restarts the poll worker, so the first poll goes out straight away and never runs alongside another.

Every `SamsungMdc` read is read while Off: none of their entries in the Samsung *MDC Protocol v15.1c* (`MultipleDisplayControl(MDC)+Protocol_v15.1c.pdf`) gives a power-state condition. The model number is read while On too, since its TV tuner byte decides the channel keys.

| Read | Query | PDF page |
| --- | --- | --- |
| Serial number | `0x0B` | 36 |
| Software version | `0x0E` | 38 |
| Model name | `0x8A` | 169 |
| Model number: panel type, model code, TV tuner | `0x10` | 40–44 |
| Device name | `0x67` | 150 |
| Network configuration: IP address, subnet mask, gateway, DNS server | `0x1B` `0x82` | 60–61 |
| IP mode | `0x1B` `0x85` | 62 |
| Remote control | `0x36` | 104 |
| All keys lock | `0x77` | 159 |
| Panel lock | `0x5F` | 142 |
| Network standby | `0xB5` | 210 |
| Auto power | `0x33` | 102 |
| Auto power off | `0xC6` `0x81` | 218 |
| No signal power off | `0xCA` `0xA1` | 256 |
| Display status: lamp, temperature, brightness sensor, signal, fan | `0x0D` | 37 |
| Panel on time | `0x83` | 162 |

Display status and panel on time are health reads; the rest are identity reads. The model code shows as its raw byte, e.g. `0x2A`. Auto power off `0x01` shows `4 hours (On)`: on a model with only Off and On, `0x01` is On (p.218).

The MD32C–MD55C user manual (`BN46-00098S-Eng(1).pdf`, PDF p.55) says MDC over RJ45 isn't available at all while that model is powered off. That covers every command, the power poll included, not a particular read, so it puts no read in the On list.

Every `LGCommercial` read is read while Off: serial number `fy`, software version `fz`, temperature `dn` and signal check `sv 02`. Neither LG manual lists these commands (`LG TV External Control (RS232 and IP).pdf`, command reference list p.5; `MFL71807902_03_Q_240507+MFL71807803_04_S_240507.pdf`, 50/55/65UR640S command reference list p.36), so nothing specifies On for them.

`NecUhdExternalControl` and `PhilipsSICP` read their identity and health Details the same way, while the display is Off and in the same poll as the power poll. NEC judges power from this poll's reply after its 1.5 s wait, and sends the reads 1.5 s apart. Philips judges power from the previous poll's reply, and sends the reads 3 s apart. While On, NEC polls input and volume and Philips polls input, volume and mute. NEC reads nothing while On. Philips reads its SICP version and channel number until they're answered: on each On poll, the SICP version 3 s after the mute poll and the channel number 6 s after that, and on Off polls among the identity reads, within the 5-read cap (see [Remote keys](#remote-keys)). Until a read has run, its Detail shows `Not read yet: read while the display is off`, or `Not read yet` for the SICP Version and Tuner. Identity reads go out on each Off poll until answered, at most 5 a poll. NEC's self-diagnosis and temperature sensors go out on the first Off poll and every 4th after, Philips's temperature and operating hours on the first and every 5th.

Both drivers track every command they send (polls, reads and control commands) in send order with `SentCommandTracker`, and match each reply to the command it answers: NEC by message type and op code, Philips by command code. A NEC NULL message, or a Philips NACK or NAV, goes to the oldest command still waiting. A NEC NULL to a power, input, volume or mute command is logged at Debug, and a NEC error result to one is logged as a Warning with an Error event. A Philips NACK or NAV to one of those commands, or to a poll, is handled as described under [Rejected commands](#rejected-commands). A Philips NACK or NAV with no command waiting sets communication to `Okay` and is logged as a Warning. Only a read's own rejection counts against that read. A Philips NAV, a NEC firmware error result, a NEC temperature sensor select or read answered with a result code other than `00`, or 3 NEC NULL messages in a row show `Not supported: <raw reply>` and stop that read until the display reconnects. A Philips NACK, or a missed or unreadable reply, counts towards the Minor read issue raised on the 3rd in a row. A reply that answers none of our commands, such as another controller polling the same display, still updates power, input and volume but counts neither for nor against a read. A Details reply with no read of ours waiting is logged at Debug and dropped. A Philips command addressed to a group (group ID 1–254) gets no ACK or report (*The SICP Commands Document V2.10*, p.9), so it isn't tracked.

`NecUhdExternalControl` starts polling 1.5 s after its connection comes up, or 1.5 s after construction when the client is already connected (a serial port). Starts requested within that 1.5 s give one poll. `PhilipsSICP` starts the same way, 1 s after its connection comes up or after construction.

Every `NecUhdExternalControl` read is read while Off. The only standby condition in the NEC *External Control* manual (`uhd-external_control.pdf`) is that Proof of Play can't be read while the display is Off (p.124), and the driver doesn't read Proof of Play.

| Read | Command | PDF page |
| --- | --- | --- |
| Model name | `C217` | 77 |
| Serial number | `C216` | 75 |
| Firmware version | `CA02` type `00` | 87 |
| MAC address | `C220` `00` | 120 |
| Power save mode | `CA0B` `00` | 100 |
| Auto power save time | `CA0B` `02` | 104 |
| Auto standby time | `CA0B` `04` | 107 |
| Self-diagnosis: faults and no signal | `B1` | 73 |
| Temperature sensors 1–3 | Set parameter `0278` `000N`, then Get parameter `0279` | 26–28 |

The manual's MAC address read on p.120 is `C22A` `02`, with the reply `C32A`. The driver sends `C220` `00`.

Self-diagnosis and the temperature sensors are health reads; the rest are identity reads. Each temperature sensor is two commands 1.5 s apart: Set parameter `0278` selects sensor N, and Get parameter `0279` reads it once the display has answered that select with result `00`. The driver doesn't check which sensor the reply confirms. The manual names three sensors on the X841UHD, X981UHD and X651UHD (p.26). A reading is a two's-complement count of 0.5 °C steps (p.28), so `0032` shows `25.0 °C` and `FFCE` shows `-25.0 °C`.

The manual gives both time settings as "00h (30h, 30h) – 78h (37h, 38h): 1 (5dec.) – 120 (600sec.)" (p.104, p.107), which leaves it open whether `00` means 0 s or 5 s. The driver shows the value × 5 s, so `78` shows `600 s` and `00` shows `0 s`; this is unverified.

NEC replies are framed by their ETX: a reply ends at the third byte from its ETX (ETX, BCC, CR), not at the first `0x0D`, since the BCC can itself be `0x0D`. On monitor ID 1, a temperature reply laid out as on p.27 has a BCC of `0x0D` at -25.0, 26.5, 33.0 and 41.5 °C, among others.

Every `PhilipsSICP` read is read while Off: none of their entries in *The SICP Commands Document V2.10* (`The SICP Commands Document V2.10.pdf`) gives a power-state condition. The SICP version and channel number are read while On too, since they decide the remote keys and the channel keys.

| Read | Get | PDF page |
| --- | --- | --- |
| Model number | `A1` `00` | 10 |
| Firmware version | `A1` `01` | 10 |
| Build date | `A1` `02` | 10 |
| Serial number | `15` | 12 |
| SICP version | `A2` `00` | 10 |
| Channel number, shown as Tuner | `C1` | 38 |
| Platform label | `A2` `01` | 10 |
| Platform version | `A2` `02` | 10 |
| IP address, with DHCP or static | `82` `01` | 59 |
| MAC address | `82` `06` | 59 |
| Power state at cold start | `A4` | 15 |
| Advanced power management | `D1` | 18 |
| Wake on LAN | `9C` | 61 |
| Remote control lock | `1D` | 47 |
| Keypad lock | `1B` | 47–48 |
| Temperature | `2F` | 11 |
| Operating hours | `0F` `02` | 11 |

Temperature and operating hours are health reads; the rest are identity reads. A model information report (`A1`) or a SICP version and platform report (`A2`) doesn't say which field it answers (p.10–11), so a late reply can't be matched to its read. After an `A1` or `A2` read goes unanswered, the other reads with that code wait for the next poll. An IP parameter report (`82`) names its field (p.59), so the IP address and MAC address reads are matched by it. IP parameters are supported from SICP 2.10 (p.59). A value that is blank, or only NULs or spaces, shows the raw reply.

`BarcoPulse` drives Barco Pulse projectors over JSON-RPC 2.0 on TCP port 9090. The page numbers below are from Barco's Pulse API reference guide for the F80, TDE9599_02 (Pulse API 1.7, catalogue 2.1.5): the port is on p.3. On every connect the driver subscribes to `system.state`, `image.window.main.source` and the `image.connector.<name>.detectedsignal` of the connector named after each source, then reads each of them once. It doesn't poll its state: state comes from the subscription's `property.changed` notifications. Its only poll is for the Details reads below.

Given the projector's numeric pass code, the driver sends `authenticate` with it first on every connect (p.6). The subscribe and the reads follow straight away, without waiting for the answer. With no pass code it skips `authenticate`, which leaves the session at normal end-user access (p.6). The pass code shows as `{"code":"***"}` in the request log.

The constructor's `sources` map ties each `Input` to the projector's source name. With no map the driver uses the default sources (SDI and HDMI): `Sdi` → `SDI` and `Hdmi1` → `HDMI`. Source names vary by model, and `image.source.list` returns the projector's own (p.22). The driver reads each source's signal from the connector with the source's name, which holds for single-connector sources such as HDMI and SDI. An object name is the name in lower case with every non-word character removed, so `DisplayPort 1` becomes `displayport1` (p.23–24), and a connector's signal is `image.connector.<name>.detectedsignal` (p.25). Each source's signal is a `BarcoPulseConnector` in `Connectors`, and its resolution, or `No signal`, shows as a Detail.

After those reads, on every connect, the driver sends a second `property.subscribe`, for `environment.alarmstate` (p.44–45) and `illumination.state` (p.28, p.48), and a `property.get` of each, whatever the power state. The other Details are read by a poll every 23 s that sends nothing unless the projector is connected and Off (`standby`, `eco` or `ready`): a `property.get` each of `system.modelname`, `system.serialnumber`, `system.articlenumber` and `system.firmwareversion` (p.121–125) on each Off poll until answered, once per connection, and `statistics.listcounters` (p.183) on the first Off poll and every 5th after. Until they're read, the identity Details show `Not read yet: read while the projector is off`. The answers show as the Model, Serial Number, Article Number, Firmware, Alarm State and Illumination Details, and as one Detail per counter, named after the counter, with its unit unless the unit is `none` or `number`. Alarm State and Illumination also follow the subscription's notifications. Alarm State shows in Warning tone for `Warning` and Error tone for `Alert`, `Error` and `Fatal`. Whenever the alarm state is anything but `Ok`, the driver calls `environment.getalarminfo` (p.138) and shows each alarm as `<severity>: <source>: <description>`, with its custom message in brackets, in the Alarms Detail, separated by `; `, or `None` when the list is empty. An `Ok` state removes the Alarms Detail, and so does losing the connection, along with Alarm State and Illumination.

An error reply to a Details request, -32001 included, raises no issue: it shows `Not supported: <reply>` in that request's Detail (the Details subscribe has none), is logged at Information, sets the communication state to Okay and is written on the request's audit entry as Rejected. A polled read that gets an error isn't sent again until the next connect. A polled read with no reply within 5 s, which is written on as NoReply, or with a reply whose `result` isn't a string (an array for the counters), counts as a miss and is asked again when that read is next due: an identity read on the next Off poll, the counters on the next 5th. The 3rd miss in a row raises a Minor read issue (`model-read`, `serial-read`, `article-number-read`, `firmware-read` or `counters-read`), and the first good reply resolves it. An empty string shows the raw reply and counts as answered. The alarm state and illumination requests sent at connect, with no reply within 5 s, are logged as a Warning and written on as NoReply, and aren't sent again until the next connect. TDE9599_02 gives each of these properties' access (R or RW) but not the access level it needs, so whether they answer at normal end-user access, with no pass code, is unverified.

Every request carries its own id, power included, and is matched to its reply with `SentCommandTracker` for 5 s from when the driver hands it to the client. An error reply is written onto the action's audit entry as Rejected. A request unanswered within 5 s is written on as NoReply; the driver checks for those every 5 s. An error reply to a power or source command, a remote key, `property.subscribe` or a `property.get` (a read, or the read sent again after a rejected power or source command) sets the communication state to Okay, after any issue it raises. An error to `authenticate`, and error -32001 to a power or source command, a remote key or the first `property.subscribe`, don't. Details requests are covered above; the rules below are for the other requests.

- `authenticate` is accepted only when it answers `"result": true` (p.6). Any other answer, an error, or no answer within 5 s raises a Critical `pass-code` issue. It doesn't set the communication state to Error. The next accepted `authenticate` clears the issue.
- Error -32001, "Access permission error", on any other request raises a Critical `access-permission-<request>` issue that quotes the reply and says whether a pass code is set. `<request>` is `system.poweron`, `system.poweroff`, `property.set image.window.main.source` (every source change), `keydispatcher.sendclickevent <key>` (a remote key, e.g. `keydispatcher.sendclickevent RC_OK`), `property.subscribe` or `property.get <property>`. TDE9599_02 doesn't list error codes; it refers to the JSON-RPC 2.0 error object (p.7). The code and message are as an F80-4K7 sends them. The next accepted answer to that same request clears the issue, and an accepted `authenticate` clears every `access-permission-` issue.
- Any other error to `system.poweron`, `system.poweroff`, a source change, a remote key or `property.subscribe` raises the ongoing `rejected-command:power`, `rejected-command:input`, `rejected-command:remote button <button>` or `rejected-command:subscribe` issue, as described under [Rejected commands](#rejected-commands). The accepted answer to a later power on or off, source change, press of the same key or subscribe resolves it.
- Any other error to a `property.get` raises nothing. It's logged at Information ("<display name> rejected the read property.get <property> with <reply>") and written on the read's audit entry as "property.get <property> answered <reply>".
- An error reply that matches no request awaiting one raises a Minor momentary `unmatched-error` issue, whatever its code. It never escalates or becomes ongoing.
- A reply that isn't JSON raises a momentary `unreadable-reply` issue.

After an error reply to a power or source command, the driver reads `system.state` or `image.window.main.source` again. That corrects the state the `Display` base set when the command went out. The answer to that read doesn't force the command again.

Requests awaiting a reply are forgotten on every change of connection state. With an `AvCodersTcpClient`, a command made while the connection is down waits in the client's send queue. The client drops it after its queue timeout and records it as Dropped on the action's audit entry. If the connection comes back first, the command is written ahead of the `authenticate`, but the driver has already forgotten it: a refusal of it raises only the `unmatched-error` issue and isn't read again. A reply to a forgotten request, or one that comes more than 5 s after its request was handed to the client, matches nothing: a result is ignored, and an error raises the `unmatched-error` issue.

`SonyRest` polls every 23 s by default (the `pollTime` argument) for Details only; it doesn't poll power or input. Each poll sends, one after another, the connection reads still owed, then `getCurrentExternalInputsStatus` on the first poll and every 5th after. The connection reads are owed from construction until answered, and again each time the client reports Error, which also restarts the count of polls. A poll stops at the first read after which the client is in Error. The methods and versions are from Sony's [REST API reference](https://pro-bravia.sony.net/remote-display-control/rest-api/reference/), and the request envelope from its [structure page](https://pro-bravia.sony.net/remote-display-control/rest-api/structure/). Each read carries its own `id`, 1001 to 1006.

| Details | Service, method and version |
| --- | --- |
| Model, Serial Number, MAC Address, Product Name, Generation | `system` `getSystemInformation` 1.0 |
| Firmware | `system` `getSystemInformation` 1.7 |
| Network: each interface's IP address, mask, gateway and DNS | `system` `getNetworkSettings` 1.0 |
| Power Saving | `system` `getPowerSavingMode` 1.0 |
| Wake-on-LAN | `system` `getWolMode` 1.0 |
| Input Signals: each input's title with `signal`, `no signal`, `not connected` or `connected` | `avContent` `getCurrentExternalInputsStatus` 1.1 |

The first five are the connection reads. An error reply with code 12, 14, 15, 404 or 501, or an HTTP 404 or 501, shows `Not supported: <reply>` in that read's Details, is logged at Information and stops that read until the client next reports Error. An HTTP 401 or 403 leaves the read owed without counting a miss; the client reports those as its `connection` issue. No reply, any other error, or a reply the driver can't read counts as a miss: the 3rd in a row raises a Minor read issue, and the first good reply resolves it.

`ColorlightDeviceControlProtocolClassB` polls every 23 s while connected. Each poll sends Detecting Sender Parameters (`0x01 0x00`, §5.2.2.1, PDF p.22–23) for the first sender, and the sender's `0xF1 0x00` report (§5.2.2.2, PDF p.23–29) shows as Details:

- Model, from the manual's model table, or `Model code <n>` for a code it doesn't list
- Version, e.g. `1.00`
- Network: `Connected, <IP address>` or `Not connected`
- Temperature, in °C
- Blackout and Freeze: `On` or `Off`
- Brightness, 0.00 to 100.00 %
- Signal, for layer 0: `<width>x<height> at <frame rate> Hz`, or `No signal`

The Details don't set the driver's power or brightness. A report is taken as 256 bytes starting with `0xF1` and with `AB AB AB AB 65` at bytes 8 to 12. The manual's length field and byte 13 aren't checked, since the manual disagrees with itself on both: its example (PDF p.28–29) is 256 bytes long but has `0xFA` (250) in byte 3, where the request has its own length, and byte 13 is `0x01` in the table but `0x00` in the example. Which is right is unverified. A request still unanswered at the next poll counts as a miss: the 3rd in a row raises the Minor `sender-parameters-read` issue, and the next report resolves it.

## Remote keys

`SamsungMdc`, `PhilipsSICP`, `BarcoPulse`, `SonyRest` and `SonySerialControl` implement `ISetTopBox` (from `AVCoders.MediaPlayer`), as `LGCommercial`, `SonySimpleIpControl` and `CecDisplay` do. `SupportedButtons` lists the keys each one sends. `SendIRCode` with any other button logs a Warning and adds an Error event, and so does a channel or subtitle function the driver doesn't support.

| Driver | Sent as | Source |
| --- | --- | --- |
| `SamsungMdc` | Virtual Remote Control `0xB0` with the key code | *MDC Protocol v15.1c*, PDF p.203–204 |
| `PhilipsSICP` | Remote Control Simulation `FE <key> 00` | *The SICP Commands Document V2.10*, p.49 |
| `BarcoPulse` | `keydispatcher.sendclickevent` with an `RC_` key | TDE9599_02, p.164–165 |
| `SonyRest` | IRCC-IP: an `X_SendIRCC` SOAP request posted to `/sony/ircc` with the key's IRCC code, as `text/xml`, with the header `SOAPACTION: "urn:schemas-sony-com:service:IRCC:1#X_SendIRCC"` | Codes from [IRCC-IP](https://pro-bravia.sony.net/remote-display-control/ircc-ip/), except PowerOff, Rewind and FastForward (Sony's `Forward`), which IRCC-IP doesn't list: those are from the response guide in the REST reference's [`getRemoteControllerInfo`](https://pro-bravia.sony.net/remote-display-control/rest-api/reference/#article-2020), whose example also holds PowerOff, and haven't been checked on a display; the SOAP envelope from the [archived IRCC-IP overview](https://web.archive.org/web/20230207190259/https://pro-bravia.sony.net/develop/integrate/ircc-ip/overview/index.html) |
| `SonySerialControl` | SIRCS, function `0x67`: `8C 00 67 03 <category> <data> <checksum>` | [Serial control commands](https://pro-bravia.sony.net/remote-display-control/serial-control/command/) |

- `SamsungMdc`, `SonyRest` and `SonySerialControl`: `ChannelUp` and `ChannelDown` send the channel keys, and `SetChannel` sends the channel's digits as number keys 250 ms apart, with no Enter, through `Numberpad` in `AVCoders.MediaPlayer`, which `CecDisplay` and `AppleTvCec` also use.
- `SamsungMdc`: `SupportedButtons` holds `ChannelUp` and `ChannelDown`, and the channel functions send, only once the model number (`0x10`) has reported Support TV (`0x00`) in its TV tuner byte (p.40–44). Until then, or after any other value, `ChannelUp`, `ChannelDown` and `SetChannel` log a Warning with the TV Tuner Detail and add an Error event. The model number is read on each poll, On or Off, until it's answered, and forgotten on each connect.
- `PhilipsSICP`: `ChannelUp` and `ChannelDown` send Channel Number Step `C3` `01` or `00`, and `SetChannel` sends Channel Number `C2` with the channel in two bytes, 0 to 9999 (p.38, displays with an internal tuner). The driver reads Channel Number Get (`C1`, p.38) on each On poll, and on Off polls within the 5-read cap, until it's answered, and forgets it on each connect. An answer shows `Yes` in the Tuner Detail and adds `ChannelUp` and `ChannelDown` to `SupportedButtons`; a NAV shows `Not supported: <reply>`. Until an answer, the channel functions log a Warning with the Tuner Detail and add an Error event.
- `BarcoPulse` has no channel functions.
- `ToggleSubtitles` sends Subtitle on `SonyRest` and CC (`A4 10`) on `SonySerialControl`. Sony lists CC for U/C/M/LA models only. `SamsungMdc`, `PhilipsSICP` and `BarcoPulse` don't support it.
- Menu sends Options on `PhilipsSICP` (`40`), `SonyRest` and `SonySerialControl` (`97 36`), and Display sends Info on `PhilipsSICP` (`0F`).
- Power, PowerOn and PowerOff keys set `DesiredPowerState` to Unknown.
- `SamsungMdc`, `PhilipsSICP` and `BarcoPulse` match each key's reply like any control command, as `remote button <button>` (see [Rejected commands](#rejected-commands)). `SonyRest` and `SonySerialControl` don't match replies to keys.
- `SamsungMdc`: the manual names `0x16` KEY_CYAN, which the driver sends as Blue, and `0x79` KEY_CONTENT, which "In a certain model" works as Home (p.204) and which the driver sends as Home. Neither has been checked on a display.
- `PhilipsSICP`: Remote Control Simulation is supported from SICP 2.10 (p.49); the command tables on p.121 and p.134 list `0xFE` as MIC Color Calibration. The driver reads the SICP version (`A2` `00`, p.10) on each On poll, and on Off polls within the 5-read cap, until it's answered, and forgets it on each connect. Until it has read a version of 2.10 or later, `SupportedButtons` holds none of the Remote Control Simulation keys, and sending one logs a Warning with the version read and adds an Error event. This gate hasn't been checked against a display.
- `SonySerialControl`: the checksum is the low byte of the sum of the bytes before it, worked out for each key. Sony's page prints `92` as the CC key's checksum; the sum gives `AA`.

## Rejected commands

`LGCommercial`, `SamsungMdc` and `PhilipsSICP` track their control commands and their power, input, volume and mute polls together, in send order, with `SentCommandTracker`. Each NG, NAK, NACK or NAV goes to the command it answers: on LG the oldest command waiting with that reply letter (`ka` power and `ma` channel both answer `a`), on Samsung the oldest with that command byte, and on Philips the oldest command waiting. A command or poll waits 1 s for its reply on LG, 10 s on Samsung and 3 s on Philips. Samsung and `SonySimpleIpControl` track a command and send it under one lock, and a command whose send throws isn't kept waiting. A Samsung NAK to the volume poll counts as its answer, so it never raises `unanswered-volume`. A connection change clears a Samsung volume poll still waiting, so a poll lost in a drop doesn't raise it at the next poll either.

A QM85R-B, in a capture on 14 Dec 2026, acknowledged power and input sets up to 7.6 s after they were sent, in send order. The ACK to a power or input set carries a power or input code (*MDC Protocol v15.1c*, p.45 and p.49–50), and in that capture each ACK carried the value its own set sent. On `SamsungMdc`, a power or input ACK that arrives while a newer command or poll of ours with that command byte is still waiting goes to the oldest one waiting as usual, but leaves the state as it is, and is logged at Debug. The newer one's ACK, or a later poll, brings the state. Volume and mute ACKs update the state as they arrive.

`SamsungMdc` is powering on from a Power On sent while `PowerState` isn't On, by `PowerOn` or by enforcing the desired power state, until the first ACK to a poll, a read or a control command other than power that arrives with no Power On or Power Off still waiting for its reply. An ACK to Power On or Power Off doesn't end it. A NAK, or an ACK that matches nothing waiting, doesn't end it either. While `PowerState` isn't On, or while the display is powering on, a NAK to an input control command raises no issue and resolves none, sets communication to `Okay`, and is logged at Debug with the reply. Its audit entry still gets `Rejected`. Once the display is up, an input poll that shows another input raises the `input` issue and sends the desired input again, and a NAK to that raises `rejected-command:input`. A NAK to any other control command raises `rejected-command:<command>` whatever the power state.

`SonySimpleIpControl` keeps each command it sends for 8 s, tracking and sending it under one lock, and gives an answer to the oldest command waiting with that four-letter command. An answer of `FFFFFFFFFFFFFFFF` or `NNNNNNNNNNNNNNNN` to a control command rejects it. `BarcoPulse` matches each reply to its request by id, as described above.

`PjLink` gives a reply to the command named by its mnemonic. For each mnemonic it keeps whether the last request sent was a query, and that request's trigger id, which the rejection's logs and audit entry carry. `ERR1` to a `POWR`, `INPT` or `AVMT` set, or `ERR2` to any set, rejects the command; `ERR1` to a `POWR`, `INPT` or `AVMT` query, or `ERR2` to any query, is a rejected read. A set's error reads as a rejected query when a query of the same mnemonic went out after the set: `SetFreeze` sends `FREZ ?` straight after its set, and a poll can follow a set before the set's reply. `ERR3`, and `ERR4` with its `projector-failure-<command>` issue, are outside this scheme.

The actions are public constants:

| Driver | Actions |
| --- | --- |
| `LGCommercial`, `SamsungMdc`, `PhilipsSICP`, `SonySimpleIpControl` | `DeviceBase.PowerAction` "power", `Display.InputAction` "input", `DeviceBase.VolumeAction` "volume", `DeviceBase.MuteAction` "mute" |
| `LGCommercial`, `SonySimpleIpControl`, `PhilipsSICP` | `Display.ChannelAction` "channel", `Display.RemoteButtonAction` "remote button" |
| `SamsungMdc` | `Display.RemoteButtonAction` "remote button" |
| `SonySimpleIpControl` | `VideoMuteAction` "video mute" |
| `BarcoPulse` | `DeviceBase.PowerAction` "power", `Display.InputAction` "input", `Display.RemoteButtonAction` "remote button", `SubscribeAction` "subscribe" |
| `PjLink` | `DeviceBase.PowerAction` "power" (`POWR`), `Display.InputAction` "input" (`INPT`), `DeviceBase.MuteAction` "mute" (`AVMT`), `FreezeAction` "freeze" (`FREZ`), `SpeakerVolumeAction` "speaker volume" (`SVOL`), `MicrophoneVolumeAction` "microphone volume" (`MVOL`) |

A command is its action plus what it acts on, never the value. A remote button command acts on the button's `RemoteButton` name, so `SendIRCode(RemoteButton.Home)` is `remote button Home` and `ChannelUp()` is `remote button ChannelUp`. The rest act on nothing: power on and power off are both `power`, every input is `input` and every channel is `channel`.

- A rejected control command raises the ongoing `rejected-command:<command>` issue, for example `rejected-command:power`: "<display name> rejected power with a 01 NG01x". The same command rejected again keeps the one issue. The action's audit entry gets `Rejected`, "power answered a 01 NG01x".
- The issue is Major unless the room program sets another severity for the action, e.g. `display.SetRejectionSeverity(DeviceBase.VolumeAction, IssueSeverity.Minor)`. While it's Major or Critical, communication shows `Degraded`.
- Only that command's own success reply resolves it: an LG OK or Samsung ACK that goes to it by the same matching, a Philips ACK, which goes to the oldest control command waiting, a Sony `0000000000000000` answer, a Barco accepted answer, or a PJLink `OK`. Other commands, polls and reconnects leave it open. Turning power on after a rejected power off resolves `rejected-command:power`, since both are `power`.
- A rejected poll raises nothing. It sets communication to `Okay`, is logged at Information ("<display name> rejected the read … with …") and writes `Rejected` on the poll's audit entry: the poll's header on LG (`ka answered a 01 NG01x`), its command byte on Samsung (`0x11 answered <reply hex>`), its command hex on Philips (`19 answered <reply hex>`), the request on Barco (`property.get system.state answered <reply>`) and the query on PJLink (`<CMD> ? answered ERR2`).
- An LG NG or Samsung NAK that matches no command waiting, such as one to another controller's command, raises the momentary `rejected-command` issue: "The display rejected command a with <reply>" or "The display rejected command 0x11 with <reply hex>". So does a Sony `NNNNNNNNNNNNNNNN` answer with no command waiting: "<display name> rejected POWR with NNNNNNNNNNNNNNNN".
- A rejected Details read on LG, Samsung or Philips sets communication to `Okay`, then counts as described above.

## Test fixtures

The test fixtures for the remote keys and channel commands, and for these reads, are built from the manuals and pages cited above, not captured from a display:

- `SamsungMdc`: model number through no signal power off
- `PhilipsSICP`: SICP version through keypad lock, and operating hours. The channel number report is the manual's example (p.38, channel 2054)
- `NecUhdExternalControl`: the power save reads and the temperature sensors, including the `FFCE` (-25.0 °C) reply on monitor ID 1, whose BCC is `0x0D`
- `BarcoPulse`: the Details requests, and the Details replies: model, serial number, article number, firmware, alarm state `Ok` and `Warning`, illumination, an empty string, counters, alarm info, no alarms, and a reply with no `result`
- `SonyRest`: every read
- `ColorlightDeviceControlProtocolClassB`: the request and the report, from the manual's examples (PDF p.23 and p.28–29)

See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for logging, tracing and the full architecture overview.
