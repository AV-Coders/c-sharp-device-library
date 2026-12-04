# AVCoders.MediaPlayer

Media player, recorder and IPTV drivers for the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Built on `AVCoders.Core`. Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.MediaPlayer
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.MediaPlayer). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## Drivers

- `LumensLc300`
  - Every command it sends, the `ST` and `LO` polls included, is tracked in send order for 5 s. An ACK or a framed NAK
    echoes the command code (RS182 *LC300_LC300S command set* LCB103, `RS182 - LC300_LC300S command set - LCB103.pdf`
    p.7) and answers the oldest command waiting with that code. The ACK to a Get LO and to a Set LO are the same bytes
    (pp.10 and 13), so send order tells them apart. A framed NAK also echoes the parameters sent (p.7), so it answers
    the oldest command with that code that was sent with parameters when it carries any, and without when it carries
    none: the NAK to a Get LO (p.13) never answers a waiting Set LO. A change of connection state, and a poll while
    the connection is down, forget every command waiting
  - A framed NAK to a control command raises the ongoing `rejected-command:<command>` issue, "<name> rejected record
    with 55-F0-04-01-15-52-43-0D", Major unless the room program sets another severity for the action, and the
    action's audit entry gets `Rejected`, "record answered <reply>". While it's Major or Critical, communication shows
    `Degraded`. The same command's ACK resolves it; another command, a poll or a reconnect leaves it open. The actions
    are public constants: `DeviceBase.PowerAction` "power" (`PowerOn` and `PowerOff`, both the standby command `SR`),
    `Recorder.RecordAction` "record", `Recorder.PauseAction` "pause", `Recorder.StopAction` "stop", `LayoutAction`
    "layout" and `VideoSourceAction` "video source", whose target is the channel (`video source channel 1`). The rest
    have no target
  - A framed NAK to a poll raises nothing. It sets communication to `Okay`, is logged at Information and writes
    `Rejected`, "Get ST answered <reply>" or "Get LO answered <reply>", on the poll's audit entry
  - A framed NAK that matches no command waiting, and the bare `15 0D` NAK the LC300 sends for data it can't read
    (p.7), raise the momentary `rejected-command` issue "The recorder rejected a command with <reply>". The bare NAK
    takes the oldest command waiting, whose audit entry gets `Rejected`, "a command answered 15-0D", so later replies
    still answer their own commands
- `ExtronSmp351`. It sets verbose mode 3 (`Esc 3CV`) 500 ms after connecting, so every reply is tagged and the SMP
  also reports front panel and other sessions' changes (SMP 300 Series User Guide 68-2238-01 P, pp. 108 and 116)
  - Every command it sends is tracked in send order: verbose mode, the `I` poll each second, the `56I`/`57I`/`58I`
    USB polls, record, stop, pause, chapter marker and the metadata reads. A tagged reply (`Vrb3`, `Inf*`, `Inf56`,
    `RcdrY1`, `RcdrB`, `Bld` and so on) answers the oldest command waiting for that tag (record commands: p. 123).
    A bare `E` code answers the oldest command still waiting for a reply, because the SMP answers in order
    (error codes: p. 109)
  - A tagged line that answers nothing, such as a verbose-mode-3 `RcdrY1`, `RcdrN1*usbrear` or `RecStart05` notice,
    still updates state and doesn't take another command's reply
  - An error to record, stop, pause or the marker raises the ongoing `rejected-command:<command>` issue, "<name>
    rejected record with E14 (Not valid for this configuration)", Major unless the room program sets another severity
    for the action, then sets communication to `Okay`. The action's audit entry gets `Rejected`, "record answered E14
    (Not valid for this configuration)". The tagged reply to record, stop, pause or the marker sets communication
    to `Okay`, and the one to a later command of the same kind (`RcdrY1`, `RcdrY0`, `RcdrY2` or `RcdrB`) resolves the
    issue; other commands, polls and reconnects leave it open. The actions are
    `Recorder.RecordAction` "record", `Recorder.StopAction` "stop", `Recorder.PauseAction` "pause" and
    `Recorder.MarkerAction` "marker", with no target
  - An error to verbose mode or a poll is logged as a Warning with the code and the command, and an error with no
    command waiting as a Warning with the raw code; neither raises an issue. Any of these commands with no reply
    within 1 s, checked at the next poll, is logged at Debug
  - Tracked commands are forgotten when the connection changes. Past 256 commands waiting, the oldest is dropped
    with a Warning
  - Metadata reads are one per poll after verbose mode: firmware (`*Q`), part number (`N`), model (`1I`),
    serial (`99I`), MAC (`98I`), then temperature (`Esc 20STAT`) and alarms (`39I`), which repeat every 10 polls
    (pp. 114 and 116). An `E10`, `E13` or `E14` to a read shows `Not supported: ` and the code in its detail, with
    no issue, and the read isn't sent again until the SMP reconnects. Any other code, a garbled alarm list or no
    reply within 1 s is a miss. A missed identity read is asked again. The third miss in a row raises a Minor issue
    for that read carrying the last raw reply or "no reply", and the first good reply resolves it
  - The alarm list is read in the manual's `[name:alarm_name],[level:alarm_level]` form (p. 116). Each active alarm
    raises its own issue, with its severity from the manual's alarm priorities (p. 88), matched in any case:
    Notify: Major; Display, Log: Minor. A Disabled alarm shows in the Alarms detail only and raises no issue. A level
    the manual doesn't list raises a Minor issue that carries the raw level. The level words a real SMP sends are
    unverified
  - Free space and record time remaining show per destination from the `I` reply, worked out again only when the
    reply changes. An `I` reply too short to give the recording state is logged as a Warning with the raw reply.
    The USB polls show each drive's partitions. A USB status that can't be read is logged as a Warning and shown
    raw in its detail, with no issue
  - No SMP has been on a bench, so no fixture in the SMP tests is a bench capture: they are invented or from the
    manual
- `MagewellDirectorPlus`
  - A command answered with a non-2xx status raises the ongoing `rejected-command:<command>` issue, "<name> rejected
    stream 1789241795392 with HTTP 403", Major unless the room program sets another severity for the action, then
    sets communication to `Okay`. The action's audit entry gets `Rejected`, "stream 1789241795392 answered HTTP 403".
    A 2xx answer sets communication to `Okay`, and one to a later command with the same action and target resolves
    the issue
  - The actions are public constants: `Recorder.RecordAction` "record", `Recorder.StopAction` "stop",
    `SwitchSceneAction` "switch scene", `TakePreviewAction` "take preview", `QuickSwitchAction` "quick switch",
    `FadeToBlackAction` "fade to black", `FreezeAction` "freeze" and `StopAllStreamsAction` "stop all streams", with
    no target; `StreamAction` "stream", whose target is the destination id; and `DeviceBase.VolumeAction` "volume"
    and `DeviceBase.MuteAction` "mute", whose target is the audio channel's name (`mute Mic 1`). Fade to black on
    and off are both `fade to black`, freeze and unfreeze are both `freeze`, starting and stopping a stream are both
    `stream <id>`, and every scene switch is `switch scene`
- `TriplePlay`
- `VitecHttp`, `VitecServer`
- `ExterityTci`
- `AppleTvCec` — power, key and channel sends go out in order with the CEC frame spacing; the calls return at once and don't wait out the spacing

## Usage

Drivers talk to hardware through a transport from `AVCoders.CommunicationClients`. See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for full wiring, logging and tracing setup.
