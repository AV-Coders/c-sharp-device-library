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

`SamsungMdc` and `LGCommercial` read their identity and health Details while the display is Off, in the same poll as the power poll. Samsung sends them straight after the power poll, judging power from the previous poll's reply as it always has; while On it polls input, volume and mute as before and reads nothing. LG polls power, input, volume and mute every poll whatever the power state, and sends the reads after the mute poll while Off. Which reads need the display On is fixed in code from the protocol manuals, and a read the manual says nothing about is read while Off. Until a read has run, its Detail shows `Not read yet: read while the display is off`. Identity reads go out on each Off poll until answered, health reads on the first Off poll and every 5th after. A NAK (Samsung) or NG (LG) shows `Not supported: <raw reply>` and stops that read until the display reconnects; 3 missed or unreadable replies in a row raise a Minor read issue, and the first good reply resolves it.

Both drivers track their reads with `SentCommandTracker` and match each reply to the read it answers: Samsung by command byte, LG by reply character. A read reply, NAK or NG that no read of ours is waiting for, such as another controller's, is logged at Debug and counts neither for nor against a read. Power, input, volume and mute replies still update the state whoever asked. When LG reconnects it restarts the poll worker, so the first poll goes out straight away and never runs alongside another.

Every `SamsungMdc` read is read while Off: none of their entries in the Samsung *MDC Protocol v15.1c* (`MultipleDisplayControl(MDC)+Protocol_v15.1c.pdf`) gives a power-state condition.

| Read | Query | PDF page |
| --- | --- | --- |
| Serial number | `0x0B` | 36 |
| Software version | `0x0E` | 38 |
| Model name | `0x8A` | 169 |
| Display status: lamp, temperature, brightness sensor, signal, fan | `0x0D` | 37 |
| Panel on time | `0x83` | 162 |

The MD32C–MD55C user manual (`BN46-00098S-Eng(1).pdf`, PDF p.55) says MDC over RJ45 isn't available at all while that model is powered off. That covers every command, the power poll included, not a particular read, so it puts no read in the On list.

Every `LGCommercial` read is read while Off: serial number `fy`, software version `fz`, temperature `dn` and signal check `sv 02`. Neither LG manual lists these commands (`LG TV External Control (RS232 and IP).pdf`, command reference list p.5; `MFL71807902_03_Q_240507+MFL71807803_04_S_240507.pdf`, 50/55/65UR640S command reference list p.36), so nothing specifies On for them.

`NecUhdExternalControl` and `PhilipsSICP` read their identity and health Details the same way, while the display is Off and in the same poll as the power poll. NEC judges power from this poll's reply after its 1.5 s wait, as it always has, and sends the reads 1.5 s apart. Philips judges power from the previous poll's reply, as it always has, and sends the reads 3 s apart. While On, NEC polls input and volume and Philips polls input, volume and mute, as before, and neither reads anything. Until a read has run, its Detail shows `Not read yet: read while the display is off`. Identity reads go out on each Off poll until answered. NEC's self-diagnosis goes out on the first Off poll and every 4th after, Philips's temperature on the first and every 5th.

Both drivers track every command they send (polls, reads and control commands) in send order with `SentCommandTracker`, and match each reply to the command it answers: NEC by message type and op code, Philips by command code. A NEC NULL message, or a Philips NACK or NAV, goes to the oldest command still waiting. A rejected NEC power, input, volume or mute command is reported as before: a NEC NULL is logged at Debug, and a NEC error result is logged as a Warning with an Error event. A Philips NACK or NAV to one of those commands, or to a poll, is handled as described under [Rejected commands](#rejected-commands). A Philips NACK or NAV with no command waiting sets communication to `Okay` and is logged as a Warning. Only a read's own rejection counts against that read. A Philips NAV, a NEC firmware error result, or 3 NEC NULL messages in a row show `Not supported: <raw reply>` and stop that read until the display reconnects. A Philips NACK, or a missed or unreadable reply, counts towards the Minor read issue raised on the 3rd in a row. A reply that answers none of our commands, such as another controller polling the same display, still updates power, input and volume as before but counts neither for nor against a read. A Details reply with no read of ours waiting is logged at Debug and dropped. A Philips command addressed to a group (group ID 1–254) gets no ACK or report (*The SICP Commands Document V2.10*, p.9), so it isn't tracked.

`NecUhdExternalControl` starts polling 1.5 s after its connection comes up, or 1.5 s after construction when the client is already connected (a serial port). Starts requested within that 1.5 s give one poll. `PhilipsSICP` starts the same way, 1 s after its connection comes up or after construction.

Every `NecUhdExternalControl` read is read while Off. The only standby condition in the NEC *External Control* manual (`uhd-external_control.pdf`) is that Proof of Play can't be read while the display is Off (p.124), and the driver doesn't read Proof of Play.

| Read | Command | PDF page |
| --- | --- | --- |
| Model name | `C217` | 77 |
| Serial number | `C216` | 75 |
| Firmware version | `CA02` type `00` | 87 |
| MAC address | `C220` `00` | 120 |
| Self-diagnosis: faults and no signal | `B1` | 73 |

The manual's MAC address read on p.120 is `C22A` `02`, with the reply `C32A`. The driver sends `C220` `00`.

Every `PhilipsSICP` read is read while Off: none of their entries in *The SICP Commands Document V2.10* (`The SICP Commands Document V2.10.pdf`) gives a power-state condition.

| Read | Get | PDF page |
| --- | --- | --- |
| Model number | `A1` `00` | 10 |
| Firmware version | `A1` `01` | 10 |
| Build date | `A1` `02` | 10 |
| Serial number | `15` | 12 |
| Temperature | `2F` | 11 |

A model information report (`A1`) doesn't say which field it answers (p.11), so a late reply can't be matched to its read. After an `A1` read goes unanswered, the other `A1` reads wait for the next poll. A value that is blank, or only NULs or spaces, shows the raw reply.

`BarcoPulse` drives Barco Pulse projectors over JSON-RPC 2.0 on TCP port 9090. The page numbers below are from Barco's Pulse API reference guide for the F80, TDE9599_02 (Pulse API 1.7, catalogue 2.1.5): the port is on p.3. On every connect the driver subscribes to `system.state`, `image.window.main.source` and the `image.connector.<name>.detectedsignal` of the connector named after each source, then reads each of them once. It doesn't poll: state comes from the subscription's `property.changed` notifications.

Given the projector's numeric pass code, the driver sends `authenticate` with it first on every connect (p.6). The subscribe and the reads follow straight away, without waiting for the answer. With no pass code it skips `authenticate`, which leaves the session at normal end-user access (p.6). The pass code shows as `{"code":"***"}` in the request log.

The constructor's `sources` map ties each `Input` to the projector's source name. With no map the driver uses the default sources (SDI and HDMI): `Sdi` → `SDI` and `Hdmi1` → `HDMI`. Source names vary by model, and `image.source.list` returns the projector's own (p.22). The driver reads each source's signal from the connector with the source's name, which holds for single-connector sources such as HDMI and SDI. An object name is the name in lower case with every non-word character removed, so `DisplayPort 1` becomes `displayport1` (p.23–24), and a connector's signal is `image.connector.<name>.detectedsignal` (p.25). Each source's signal is a `BarcoPulseConnector` in `Connectors`, and its resolution, or `No signal`, shows as a Detail.

Every request carries its own id, power included, and is matched to its reply with `SentCommandTracker` for 5 s from when the driver hands it to the client. An error reply is written onto the action's audit entry as Rejected. A request unanswered within 5 s is written on as NoReply; the driver checks for those every 5 s. An error reply to a power or source command, to `property.subscribe` or to a `property.get` (a read, or the read sent again after a rejected power or source command) sets the communication state to Okay, after any issue it raises. An error to `authenticate`, and error -32001 to anything but a `property.get`, don't.

- `authenticate` is accepted only when it answers `"result": true` (p.6). Any other answer, an error, or no answer within 5 s raises a Critical `pass-code` issue. It doesn't set the communication state to Error. The next accepted `authenticate` clears the issue.
- Error -32001, "Access permission error", on any other request raises a Critical `access-permission-<request>` issue that quotes the reply and says whether a pass code is set. `<request>` is `system.poweron`, `system.poweroff`, `property.set image.window.main.source` (every source change), `property.subscribe` or `property.get <property>`. TDE9599_02 doesn't list error codes; it refers to the JSON-RPC 2.0 error object (p.7). The code and message are as an F80-4K7 sends them. The next accepted answer to that same request clears the issue, and an accepted `authenticate` clears every `access-permission-` issue.
- Any other error to `system.poweron`, `system.poweroff`, a source change or `property.subscribe` raises the ongoing `rejected-command:power`, `rejected-command:input` or `rejected-command:subscribe` issue, as described under [Rejected commands](#rejected-commands). The accepted answer to a later power on or off, source change or subscribe resolves it.
- Any other error to a `property.get` raises nothing. It's logged at Information ("<display name> rejected the read property.get <property> with <reply>") and written on the read's audit entry as "property.get <property> answered <reply>".
- An error reply that matches no request awaiting one raises a Minor momentary `unmatched-error` issue, whatever its code. It never escalates or becomes ongoing.
- A reply that isn't JSON raises a momentary `unreadable-reply` issue.

After an error reply to a power or source command, the driver reads `system.state` or `image.window.main.source` again. That corrects the state the `Display` base set when the command went out. The answer to that read doesn't force the command again.

Requests awaiting a reply are forgotten on every change of connection state. With an `AvCodersTcpClient`, a command made while the connection is down waits in the client's send queue. The client drops it after its queue timeout and records it as Dropped on the action's audit entry. If the connection comes back first, the command is written ahead of the `authenticate`, but the driver has already forgotten it: a refusal of it raises only the `unmatched-error` issue and isn't read again. A reply to a forgotten request, or one that comes more than 5 s after its request was handed to the client, matches nothing: a result is ignored, and an error raises the `unmatched-error` issue.

## Rejected commands

`LGCommercial`, `SamsungMdc` and `PhilipsSICP` track their control commands and their power, input, volume and mute polls together, in send order, with `SentCommandTracker`. Each NG, NAK, NACK or NAV goes to the command it answers: on LG the oldest command waiting with that reply letter (`ka` power and `ma` channel both answer `a`), on Samsung the oldest with that command byte, and on Philips the oldest command waiting. A command waits 1 s for its reply on LG and Samsung, and 3 s on Philips. Samsung and `SonySimpleIpControl` track a command and send it under one lock, and a command whose send throws isn't kept waiting. A Samsung NAK to the volume poll counts as its answer, so it never raises `unanswered-volume`.

`SonySimpleIpControl` keeps each command it sends for 8 s, tracking and sending it under one lock, and gives an answer to the oldest command waiting with that four-letter command. An answer of `FFFFFFFFFFFFFFFF` or `NNNNNNNNNNNNNNNN` to a control command rejects it. `BarcoPulse` matches each reply to its request by id, as described above.

`PjLink` gives a reply to the command named by its mnemonic. For each mnemonic it keeps whether the last request sent was a query, and that request's trigger id, which the rejection's logs and audit entry carry. `ERR1` to a `POWR`, `INPT` or `AVMT` set, or `ERR2` to any set, rejects the command; `ERR1` to a `POWR`, `INPT` or `AVMT` query, or `ERR2` to any query, is a rejected read. A set's error reads as a rejected query when a query of the same mnemonic went out after the set: `SetFreeze` sends `FREZ ?` straight after its set, and a poll can follow a set before the set's reply. `ERR3`, and `ERR4` with its `projector-failure-<command>` issue, are outside this scheme.

The actions are public constants:

| Driver | Actions |
| --- | --- |
| `LGCommercial`, `SamsungMdc`, `PhilipsSICP`, `SonySimpleIpControl` | `DeviceBase.PowerAction` "power", `Display.InputAction` "input", `DeviceBase.VolumeAction` "volume", `DeviceBase.MuteAction` "mute" |
| `LGCommercial`, `SonySimpleIpControl` | `Display.ChannelAction` "channel", `Display.RemoteButtonAction` "remote button" |
| `SonySimpleIpControl` | `VideoMuteAction` "video mute" |
| `BarcoPulse` | `DeviceBase.PowerAction` "power", `Display.InputAction` "input", `SubscribeAction` "subscribe" |
| `PjLink` | `DeviceBase.PowerAction` "power" (`POWR`), `Display.InputAction` "input" (`INPT`), `DeviceBase.MuteAction` "mute" (`AVMT`), `FreezeAction` "freeze" (`FREZ`), `SpeakerVolumeAction` "speaker volume" (`SVOL`), `MicrophoneVolumeAction` "microphone volume" (`MVOL`) |

A command is its action plus what it acts on, never the value. A remote button command acts on the button's `RemoteButton` name, so `SendIRCode(RemoteButton.Home)` is `remote button Home` and `ChannelUp()` is `remote button ChannelUp`. The rest act on nothing: power on and power off are both `power`, every input is `input` and every channel is `channel`.

- A rejected control command raises the ongoing `rejected-command:<command>` issue, for example `rejected-command:power`: "<display name> rejected power with a 01 NG01x". The same command rejected again keeps the one issue. The action's audit entry gets `Rejected`, "power answered a 01 NG01x".
- The issue is Major unless the room program sets another severity for the action, e.g. `display.SetRejectionSeverity(DeviceBase.VolumeAction, IssueSeverity.Minor)`. While it's Major or Critical, communication shows `Degraded`.
- Only that command's own success reply resolves it: an LG OK or Samsung ACK that goes to it by the same matching, a Philips ACK, which goes to the oldest control command waiting, a Sony `0000000000000000` answer, a Barco accepted answer, or a PJLink `OK`. Other commands, polls and reconnects leave it open. Turning power on after a rejected power off resolves `rejected-command:power`, since both are `power`.
- A rejected poll raises nothing. It sets communication to `Okay`, is logged at Information ("<display name> rejected the read … with …") and writes `Rejected` on the poll's audit entry: the poll's header on LG (`ka answered a 01 NG01x`), its command byte on Samsung (`0x11 answered <reply hex>`), its command hex on Philips (`19 answered <reply hex>`), the request on Barco (`property.get system.state answered <reply>`) and the query on PJLink (`<CMD> ? answered ERR2`).
- An LG NG or Samsung NAK that matches no command waiting, such as one to another controller's command, raises the momentary `rejected-command` issue: "The display rejected command a with <reply>" or "The display rejected command 0x11 with <reply hex>". So does a Sony `NNNNNNNNNNNNNNNN` answer with no command waiting: "<display name> rejected POWR with NNNNNNNNNNNNNNNN".
- A rejected Details read on LG, Samsung or Philips sets communication to `Okay`, then counts as described above.

See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for logging, tracing and the full architecture overview.
