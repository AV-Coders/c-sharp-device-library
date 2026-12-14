# Migrating to the release where SamsungMdc waits 10 s for a reply

`SamsungMdc` now handles late replies, an input set the display rejects while it wakes, and a
volume poll lost in a drop differently. The details are under Rejected commands in the
`AVCoders.Display` README.

- A control command now waits 10 s for its reply, up from 1 s. The power, input, volume and mute
  polls are tracked with the control commands, so they share the 10 s window. A poll the display
  doesn't answer stays waiting for 10 s, and within that time a reply with its command byte goes
  to the poll before a later set. Reads still wait 1 s. Before, an ACK more than 1 s late
  matched nothing, so it left that command's `rejected-command:<command>` issue open.
- A power or input ACK that arrives while a newer command or poll of ours with the same command
  byte is still waiting no longer updates the state. Before, a late echo of an older set could
  raise `power-state` or `input` and send the desired state again. Volume and mute ACKs update
  the state as before.
- A NAK to an input control command while `PowerState` isn't On, or while the display is
  powering on, no longer raises `rejected-command:input`. It sets communication to `Okay`, is
  logged at Debug, and its audit entry still gets `Rejected`. Powering on starts with a Power On
  sent while `PowerState` isn't On. It ends at the first ACK to a poll, a read or a control
  command other than power that arrives with no Power On or Power Off still waiting for its
  reply.
- A connection change clears a volume poll still waiting, so a poll lost in a drop no longer
  raises `unanswered-volume` at the next poll.

# Migrating to the release where ScreenTechnicsConnect reads the module's replies

The Screen Technics IP Connect protocol document (§14, §16) says to connect, send the command
and immediately disconnect. `ScreenTechnicsConnect` still connects for each command, and
disconnects `moveSeconds` after the last one. It now reads the module's replies, and its
`DeviceSendsResponses` is true.

In 2026.12.3 it showed `SendOnly` while connected and `NotAttempted` between moves. Before that,
it showed `Okay` as each command was sent.

## Its communication state

- The module acknowledges a command with the command number plus 100, followed by two fields
  this driver doesn't read; what they mean is unverified. `33 1` is acknowledged with
  `  133,    1,    1`. The driver tracks each command it sends with a `SentCommandTracker`. An
  acknowledgement of one of them within `ScreenTechnicsConnect.ReplyTimeout` (5 s) of the send
  sets `Okay`. Other replies change nothing, including the `9999` status change. A reply split
  across reads is read once its line ends.
- It shows `Unknown` from startup until the first acknowledgement.
- The driver's own disconnect after a move, and its next connect, leave the state as it was, so
  `Okay` stays `Okay` between moves.
- A connect that fails shows `NotConnected` for the rest of that move. A command still waiting
  for the connection when its move ends is dropped, not sent on a later connection. The driver
  then sets `Error` and raises the Critical `communication` issue
  "The command 33 1 was not sent. `<reason>`". The reason is the client's `ConnectionReason`
  description, or "The connection to `<host>`:`<port>` never came up" when the client has
  none. A failed connect on a later move keeps the `Error`. The next acknowledgement sets
  `Okay` and resolves the issue.
- A command with no acknowledgement within 5 s is a missed reply. It's written onto its press's
  audit entry as a `NoReply` outcome, "No reply to 33 1 within 5 s". The 3rd missed reply in a
  row, across moves, sets `NotResponding` and raises the Critical `communication` issue "No
  reply to the last 3 commands". The next acknowledgement sets `Okay` and resolves it.

## Counting missed replies

`DeviceBase` has a new protected `ReplyMissed()`, for a driver that times out each command's
reply instead of polling. A driver calls it once for each command whose reply didn't come. It
uses the same count as `PollSent()` and counts nothing in the same cases: while the device is
`NotConnected`, `NotAttempted` or `Error`, or while `DeviceSendsResponses` is false. The 3rd
call in a row (`MaxSilentPolls`) sets `NotResponding` and raises the Critical `communication`
issue "No reply to the last 3 commands". A reply that sets `Okay` starts the count again.

`PollSent()` is unchanged. It sets `NotResponding` on the poll sent after 3 unanswered ones,
with "No reply to the last 3 polls".

## A driver that disconnects between commands

`DeviceBase` has a new protected `DisconnectsBetweenCommands`. A driver that connects for each
command and disconnects afterwards sets it true in its constructor, before its first
`Disconnect()`. Setting it true turns `NotConnected` or `NotAttempted` into `Unknown`. While
it's true, `FollowConnectionState` maps the client's state like this:

- Disconnected on request, and Connecting: the state and the count of unanswered polls or
  missed replies don't change.
- Disconnected or Error, not on request (a failed connect): `NotConnected`, and the count
  starts again, as for other drivers. `NotResponding` and `Error` stay.
- Connected: as for other drivers.

The client's `connection` issue escalates only after `ConnectionIssueThreshold` (2 minutes by
default) of failures, and each disconnect on request clears them. A driver like this reports a
command it couldn't send with `ReportCommunicationError(reason)`.

Drivers that leave it false are unchanged.

# Migrating to the release where BiampTtp takes a level's range from a rejected set

When the Tesira rejects a `set level` because the value is outside the level's range, its `-ERR`
gives the range: `-ERR INVALID_PARAMETER Value out of range: attr:level min:-15 max:-7 val:-5.76`.
This error form isn't in Biamp's Tesira Text Protocol manual; it's what firmware 5.2.0.8 answers
and what a live unit (firmware unknown) answered.

`BiampTtp` now sets that level's range from the `min` and `max` in it, through `SetMinGain` and
`SetMaxGain` as a `get minLevel` or `get maxLevel` reply does, and logs it at Information. The
reported level is converted into the new range at once: the dB its old percentage stood for is
reported as a percentage of the new range. A `get level` follows, and its reply replaces that.
Later `SetLevel`, `LevelUp` and `LevelDown` calls on that level use the new range. `LevelUp` and
`LevelDown` step from the converted level until the `get level` reply or a publish replaces it.
An error giving the range the level already has changes no range, and the range isn't logged or
the level read again.

Before, a level's range changed only when `get minLevel` and `get maxLevel` were answered, when a
level was added, on connect and on each `Reinitialise`.

- The rejected set isn't sent again. Its `rejected-command:set level <tag> <index>` issue and
  audit outcome are as before, and the `+OK` to a later set of that level resolves the issue.
- Other levels' ranges don't change.
- A `-ERR` without `attr:level min:… max:…`, or to a command other than a level set, is handled as
  before.
- The next `Reinitialise` reads `get minLevel` and `get maxLevel` again, and their replies replace
  the range.

# Migrating to the release where CommunicationState gained Degraded

`CommunicationState` has one new value, appended after `SendOnly`:

| Value | Integer | Meaning |
| --- | --- | --- |
| `Degraded` | 7 | `Okay` or `SendOnly`, with an ongoing Major or Critical issue other than `communication` |

A `switch` on `CommunicationState` needs an arm for `Degraded`, or its `default` arm takes it.

## When it shows

`DeviceBase` shows `Degraded` in place of `Okay` or `SendOnly` while the device has an ongoing
Major or Critical issue under any key except `communication`. Minor issues leave it `Okay`.
`NotConnected`, `NotResponding` and `Error` show over it, and `Unknown` and `NotAttempted` are
unaffected.

The issues drive it, not the replies. A driver that sets `CommunicationState =
CommunicationState.Okay` while such an issue is open leaves it `Degraded`. Resolving the last
one, or lowering it to Minor, moves it back to `Okay` or `SendOnly`. Each change is announced
through `CommunicationStateHandlers` and `OnCommunicationStateChanged`, in order, like any other.
Underneath, the driver's own state is unchanged, so polls, `NotResponding` and reconnects work as
before.

An announcement now carries the value that holds when it's delivered, not when the change was
made. When changes pile up behind one being delivered (a set made inside a handler, or on another
thread meanwhile), handlers get the latest value once, and a value that's already been replaced
isn't announced. A set made outside a handler, with nothing else being delivered, is announced
as before.

Existing Major issues now show `Degraded` too. For example:

- `power-state` and `input` while a display's polled power or input differs from what was asked for
- `bad-control:<name>` on the Q-SYS, Yamaha and Biamp drivers
- a momentary issue that has escalated to Major, such as BiampTtp's `unanswered-query`
- CasambiNetwork's `inventory`, and TrippLitePdu's `input-redundancy`
- a driver's own comms key (`login`, `password`, `session`, …) that's still open when the
  driver sets `Okay`

## Is the device answering?

`DeviceBase.IsAnswering()` is true while the device is answering: `Okay`, and `Degraded` shown
over `Okay`. A one-way device is never answering, so it's false for `SendOnly` and for `Degraded`
shown over `SendOnly`. Code that compares `CommunicationState == CommunicationState.Okay` to mean
"the device is answering" uses `IsAnswering()` instead. `ServerEdgePdu` does, so it still sends
outlet commands while `Degraded`.

## A rejected command raises an issue for that command

A command is a `ControlCommand(Action, Target)` record in `AVCoders.Core`: the action plus what
it acts on, never the value being set. `new ControlCommand("recall preset", "Narrow")` reads
"recall preset Narrow", and `new ControlCommand("zoom")` reads "zoom". Each preset is its own
command; zooming in and zooming out are both `zoom`.

`ReportCommandRejected(triggerId, command, reply)` (protected, on `DeviceBase`):

- raises an ongoing issue under `rejected-command:<command>`, for example
  `rejected-command:recall preset Narrow`, with the message `<device name> rejected <command>
  with <reply>`
- uses Major, unless the room program set another severity for the action
- sets `Okay` after raising the issue, so the device goes straight to `Degraded` while the
  issue is Major or Critical, with no `Okay` announced first
- marks the action's audit entry Rejected, `<command> answered <reply>`

It does nothing while `DeviceSendsResponses` is false, since no reply could ever resolve the
issue.

The same command rejected again keeps the one issue, with its message updated when the reply
differs. `ReportCommandAccepted(command)` resolves it, then sets `Okay`, so a device coming
back from `NotResponding`, `Error` or `Unknown` through that reply announces `Okay` with no
`Degraded` first; a driver calls it on that command's own success reply, in place of setting
`Okay` itself on that reply. Other commands, polls, replies and reconnects leave it open. Issues live in
memory, so a program restart clears it. Setting `DeviceSendsResponses` to false resolves every
open rejection issue, since no reply can confirm those commands again.

`SetRejectionSeverity(action, severity)` (public, on `DeviceBase`) sets the severity for every
command of that action, and changes the action's open issues to it. A Minor severity leaves the
device `Okay`:

```csharp
camera.SetRejectionSeverity(SonyVisca.RecallPresetAction, IssueSeverity.Minor);
```

`ReportReadRejected(triggerId, read, reply)` (protected, on `DeviceBase`) is the counterpart for a
rejected read or poll: it raises nothing, sets `Okay`, logs "<Name> rejected the read <read> with
<reply>" at Information, and marks the read's audit entry Rejected, `<read> answered <reply>`.

`DeviceBase.PowerAction` is "power", the one power action for every driver.
`DeviceBase.VolumeAction` "volume" and `DeviceBase.MuteAction` "mute" are shared the same way.

`ReportRejected` and its momentary `rejected-command` issue are unchanged. `LGCommercial`,
`SamsungMdc`, `LumensLc300`, `SonyVisca`, `SonySimpleIpControl`, `QsysQrc` and `BiampTtp` call it
for an error that matches no waiting command, `LumensLc300` also for its bare NAK, `QsysEcp` for a
`control_read_only` or `core_read_only` that names no control, and `BlustreamAmf41W` for every
`[FAIL]`.

As for any issue, raising a rejection issue adds an Error event with its message, and resolving it
adds `Resolved: rejected-command:<command>`.

## Removed and moved constants

- `QsysEcp.ReadOnlyIssueKey` ("read-only-control") is removed. See [QsysEcp](#qsysecp).
- `QsysQrc.RejectedIssueKey` ("rejected-request") is removed. See [QsysQrc](#qsysqrc).
- `SonyVisca.PowerAction` moved to `DeviceBase.PowerAction`. `SonyVisca.PowerAction` still
  compiles, since `SonyVisca` derives from `DeviceBase`.

## SonyVisca, AverVisca and the IV-CAMs

The actions are public constants:

| Driver | Actions |
| --- | --- |
| `SonyVisca`, and every driver built on it | `DeviceBase.PowerAction` "power", `ZoomAction` "zoom", `PanTiltAction` "pan/tilt", `FocusAction` "focus", `RecallPresetAction` "recall preset", `SavePresetAction` "save preset" |
| `ITrackingCamera` (`AverVisca`, `CrestronIvCamI12`) | `ITrackingCamera.SetTrackingAction` "set tracking" |
| `CrestronIvCamI12` | `SelectCameraAction` "select camera", `SetIntelligentSwitchingAction` "set intelligent switching", `SetCompanionCameraAction` "set companion camera", `ClearCompanionCamerasAction` "clear companion cameras" |

A preset command's target is the preset's name in `PresetNames`, or its number when it has
none. A set companion camera command's target is the companion's number.

- An error reply to a control command used to raise the momentary `rejected-command` issue
  "The camera rejected <description> with <reply>". It now raises the ongoing
  `rejected-command:<command>` issue "<Name> rejected <command> with <reply>". The same
  command's completion resolves it; its ACK doesn't.
- A recall rejected after its ACK clears the preset, when that preset is still the last one
  recalled: `LastRecalledPreset` becomes `CameraBase.NoActivePreset` and `OnPresetCleared`
  fires, as it does after a pan/tilt or zoom stop. A recall rejected without an ACK changes
  nothing, even when it asked for the preset that's already recalled.
- An `AverVisca.SetTracking` rejected after its ACK sets `TrackingMode` to `Unknown`, when the
  mode is still the one it asked for. One rejected without an ACK changes nothing.
- `CrestronIvCamI12` undoes nothing on a rejection. Its poll reads tracking, intelligent
  switching, the active camera and the companion addresses back from the camera.
- An error reply no longer sets `Okay` before it's matched. A rejected command raises its issue
  first, so from `NotResponding`, `Error` or `Unknown` a Major rejection is announced as
  `Degraded` alone, not `Okay` then `Degraded`. Other replies set `Okay` as before.
- An error that matches no waiting command still raises the momentary `rejected-command` issue
  "The camera rejected a command with <reply>".
- An error reply to the power poll or to an IV-CAM-I12 query no longer raises the momentary
  `rejected-command` issue. It still logs an Error line, adds the `Unable to query …` event,
  marks the audit entry Rejected and sets `Okay`. Version and pan/tilt status errors are
  unchanged.
- Power, zoom, pan/tilt and focus commands now carry their command, so their errors name it.
  They used to be reported as "a command". With IP headers they are now also kept by sequence
  number, which they weren't before.
- The `Unable to <command>: <error>` event and the audit text name the command without its
  value. Preset commands read as before. The others change:
  - `AverVisca`: `set tracking to <mode>` is now `set tracking`.
  - `CrestronIvCamI12`: `start tracking` and `pause tracking` are now `set tracking`;
    `select camera <n>` is now `select camera`; `turn intelligent switching on` and `off` are
    now `set intelligent switching`; `set companion camera <n> to <address>` is now
    `set companion camera <n>`; `clear the companion cameras` is now `clear companion cameras`.
  - Power, zoom, pan/tilt and focus errors used to add only the error text as the event. They
    now add `Unable to power: …`, `Unable to zoom: …` and so on.
- In a driver derived from `SonyVisca`, `SendCommand(bytes, description, onCompleted)` is now
  `SendCommand(bytes, command, onCompleted, onRejected)`, and the `ControlCommand` is required.

## The other drivers' actions

These drivers now raise `rejected-command:<command>` for a rejected control command, and publish
their actions as constants:

| Driver | Actions | Target |
| --- | --- | --- |
| `LGCommercial`, `SamsungMdc`, `PhilipsSICP`, `SonySimpleIpControl` | `DeviceBase.PowerAction` "power", `Display.InputAction` "input", `DeviceBase.VolumeAction` "volume", `DeviceBase.MuteAction` "mute" | none |
| `BarcoPulse` | `DeviceBase.PowerAction` "power", `Display.InputAction` "input", `SubscribeAction` "subscribe" | none |
| `LGCommercial`, `SonySimpleIpControl` | `Display.ChannelAction` "channel" | none |
| `LGCommercial`, `SonySimpleIpControl` | `Display.RemoteButtonAction` "remote button" | the `RemoteButton` name: `SendIRCode(RemoteButton.Home)` is `remote button Home`, `ChannelUp()` is `remote button ChannelUp` |
| `SonySimpleIpControl` | `VideoMuteAction` "video mute" | none |
| `PjLink` | `DeviceBase.PowerAction` "power", `Display.InputAction` "input", `DeviceBase.MuteAction` "mute", `FreezeAction` "freeze", `SpeakerVolumeAction` "speaker volume", `MicrophoneVolumeAction` "microphone volume" | none |
| `YamahaXmv` | `Dsp.SetAction` "set" | the control the set writes: `level A`, `mute B`, `power`, or a string control's name (`C Polarity`, `C Input Select`, `Input Select`); the address for any other parameter |
| `BoseCspSoIP` | `Dsp.SetAction` "set" | `level <name>` for a level, `mute <name>` for a mute, `<name>` for a selector |
| `QsysEcp`, `QsysQrc` | `Dsp.SetAction` "set" | the control name |
| `QsysQrc` | `RecallSnapshotAction` "recall snapshot" | `<name> <snapshot>`, e.g. `recall snapshot Room 7` |
| `BiampTtp` | `Dsp.SetAction` "set" | `level <tag> <index>`, `mute <tag> <index>` or `state <tag> <index>` |
| `BiampTtp` | `RecallPresetAction` "recall preset" | the preset's number or name |
| `GlobalCacheContactClosure` | `SetRelayAction` "set relay" | `<module>:<relay>`, e.g. `set relay 1:4` |
| `ExtronSisMatrix`: `ExtronIn16Xx`, `ExtronIn18Xx`, `ExtronSw`, `ExtronDtpCpxx`, `ExtronDtp2Cp82` | `RouteAction` "route" | the plane for a tie to every output (`route All`); `<plane> output <n>` for one output (`route Vid output 2`); `<plane> output <a>,<b>` for an `ExtronDtpCpxx` tie to a list of outputs (`route All output 1,3`) |
| `ExtronSisMatrix`: `ExtronIn16Xx`, `ExtronIn18Xx` | `SetSettingAction` "set" | the setting's label: `set Video Mute 1A`, `set Sync Timeout` |
| `ExtronDtpCpBase`: `ExtronDtpCpxx`, `ExtronDtp2Cp82` | `SyncTimeoutAction` "sync timeout" | `output <n>` on `ExtronDtpCpxx`; none on `ExtronDtp2Cp82` |
| `ExtronDtp2Cp82` | `LoopOutAction` "loop out" | none |
| `LumensLc300` | `DeviceBase.PowerAction` "power", `Recorder.RecordAction` "record", `Recorder.PauseAction` "pause", `Recorder.StopAction` "stop", `LayoutAction` "layout" | none |
| `LumensLc300` | `VideoSourceAction` "video source" | `channel <n>` |
| `ExtronSmp351` | `Recorder.RecordAction` "record", `Recorder.StopAction` "stop", `Recorder.PauseAction` "pause", `Recorder.MarkerAction` "marker" | none |
| `MagewellDirectorPlus` | `Recorder.RecordAction` "record", `Recorder.StopAction` "stop", `SwitchSceneAction` "switch scene", `TakePreviewAction` "take preview", `QuickSwitchAction` "quick switch", `FadeToBlackAction` "fade to black", `FreezeAction` "freeze", `StopAllStreamsAction` "stop all streams" | none |
| `MagewellDirectorPlus` | `StreamAction` "stream" | the destination id, e.g. `stream 1789241795392` |
| `MagewellDirectorPlus` | `DeviceBase.VolumeAction` "volume", `DeviceBase.MuteAction` "mute" | the audio channel's name, e.g. `mute Mic 1` |
| `TrippLitePdu` | `DeviceBase.PowerAction` "power", `CycleAction` "cycle" | `outlet <device index>.<outlet number>`, such as `outlet 1.1` |
| `ThorRf11IqPdu` | `DeviceBase.PowerAction` "power" | the outlet's name |
| `ThorRf11IqPdu` | `BuzzerAction` "buzzer" | `circuit <n>` |
| `ThorRf11IqPdu` | `SilenceBuzzerAction` "silence buzzer" | none |

Power on and power off are both `power`, every input is `input`, every scene switch is `switch
scene`, fade to black on and off are both `fade to black`, freeze and unfreeze are both `freeze`,
and starting and stopping a stream are both `stream <id>`.

Only the command's own success reply resolves its issue: the reply the driver matches to that
command. Each of these drivers raises the issue before it sets `Okay`, so a device coming back from
`NotResponding`, `Error` or `Unknown` with a Major rejection is announced as `Degraded` alone.

## LGCommercial, SamsungMdc and PhilipsSICP

LG and Samsung now track their power, input, volume and mute polls with their control commands, in
send order. LG gives a reply to the oldest command waiting with that reply letter, and Samsung to
the oldest waiting with that command byte. Philips already tracked every command: a NACK or NAV
goes to the oldest command waiting, and an ACK to the oldest control command waiting, as before.

- An LG NG used to raise the momentary `rejected-command` issue "The display rejected command a
  with a 01 NG01x", with no audit outcome. An NG to a control command now raises the ongoing
  `rejected-command:power` issue (or the command's) "<Name> rejected power with a 01 NG01x", and its
  audit entry gets "power answered a 01 NG01x". An NG to a poll raises nothing: it sets `Okay`, logs
  "<Name> rejected the read ka with a 01 NG01x" at Information, and writes "ka answered a 01 NG01x" on
  the poll's audit entry. An NG with no command waiting is unchanged.
- An LG NG to a Details read (`fy`, `fz`, `dn`, `sv`) now also sets `Okay`.
- A Samsung NAK used to raise the momentary `rejected-command` issue "The display rejected command
  0x11 with <reply hex>", with no audit outcome. A NAK to a control command now raises the ongoing
  issue "<Name> rejected power with <reply hex>", and its audit entry gets "power answered <reply
  hex>". A NAK to a poll raises nothing: it sets `Okay`, logs "<Name> rejected the read 0x11 with
  <reply hex>" at Information, and writes "0x11 answered <reply hex>" on the poll's audit entry. A
  NAK to the volume poll counts as its answer, so it no longer raises the momentary
  `unanswered-volume` issue "The volume poll was not answered" at the next poll. A NAK with no
  command waiting is unchanged.
- A Samsung or `SonySimpleIpControl` command whose send throws is no longer kept waiting for a
  reply, so a later answer can't be given to it. The communication Error for the failed send is
  reported after the send lock is released.
- A Philips NACK or NAV to a control command or a poll used to raise the momentary
  `rejected-command` issue "The display rejected the command 1801 with <reply hex>", and the audit
  outcome "the command 1801 answered <reply hex>". To a control command it now raises the ongoing
  issue "<Name> rejected power with <reply hex>", with the audit outcome "power answered <reply
  hex>". To a poll it raises nothing: it sets `Okay`, logs "<Name> rejected the read 19 with <reply
  hex>" at Information, and writes "19 answered <reply hex>". A NACK or NAV to a Details read, or
  with no command waiting, is handled as before.

## YamahaXmv

An `ERROR` to a set used to raise the momentary `rejected-command` issue naming the whole command
line, value included: "The amp rejected set <address> 0 0 1 with ERROR set InvalidArgument", with
the audit outcome "set <address> 0 0 1 answered ERROR set InvalidArgument". It now raises an
ongoing issue named for the control the set writes, such as `rejected-command:set mute B` "<Name>
rejected set mute B with ERROR set InvalidArgument", with the audit outcome "set mute B answered
ERROR set InvalidArgument". Levels read `level A`, power `power`, and the string controls their
names: `C Polarity`, `C Input Select`, `Input Select`. A set of any other address, such as one sent
from the comms console, is named by its address. The `OK` or `OKm` to a later set of the same
control resolves it; a `NOTIFY set`, a get or a set of another control doesn't. Other `ERROR`
replies now raise their issue, or show the read as not supported, missed or a bad control, before
setting `Okay`, where they used to set `Okay` first.

## GlobalCacheContactClosure

An `ERR_` or `unknowncommand` reply used to raise the momentary Minor `rejected-command` issue "The
Global Cache rejected setstate,1:4,1 with ERR_1:4,003", with the audit outcome "setstate,1:4,1
answered ERR_1:4,003".

- To a `setstate` it now raises the ongoing Major `rejected-command:set relay 1:4` issue "<Name>
  rejected set relay 1:4 with ERR_1:4,003", with the audit outcome "set relay 1:4 answered
  ERR_1:4,003". The `state` reply to a later `setstate` of that relay resolves it; a `state` reply to
  a `getstate` doesn't.
- To a `getstate` it raises nothing: it sets `Okay`, logs "<Name> rejected the read getstate,1:4
  with ERR_1:4,003" at Information, and writes "getstate,1:4 answered ERR_1:4,003" on
  the read's audit entry.

## Extron SIS switchers

`ExtronIn16Xx`, `ExtronIn18Xx`, `ExtronSw`, `ExtronDtpCpxx` and `ExtronDtp2Cp82`: an `E` code to any
command other than a metadata query used to raise the momentary `rejected-command` issue "The switcher
rejected 11*1! with E01", with the audit outcome "11*1! answered E01".

- To a control command it now raises the ongoing `rejected-command:route All output 1` issue (or
  the command's) "<Name> rejected route All output 1 with E01", with the audit outcome "route All
  output 1 answered E01". The reply that answers that command resolves it, so a tie of any input to
  the same output and plane does; a tie on another plane or output doesn't. A tie to a list of
  outputs is its own command.
- To any other command (such as a tie read, a name or HDCP read, verbose mode or the loop out read)
  it raises nothing: it sets `Okay`, logs "<Name> rejected the read <command> with <code>" at Information,
  and writes "<command> answered <code>" as before. `ExtronDtpCpxx` still logs the `E13` to an output
  HDCP probe at Debug.
- Metadata queries, and an `E` code with no command waiting, are handled as before.
- `ExtronIn18Xx`: an `AuswP` or `AuswT` reply is no longer matched to a command, so it can't
  answer a waiting `SetAutoSwitch`. It still sets `Okay` and is logged at Debug.

## LumensLc300

Every NAK used to raise the momentary `rejected-command` issue "The recorder rejected a command with
<reply>", with no audit outcome. Commands and the `ST` and `LO` polls are now tracked in send order
for 5 s. An ACK goes to the oldest command waiting with its command code. A framed NAK echoes the
parameters sent (RS182 p.7), so it goes to the oldest command waiting with its command code that
was sent with parameters when the NAK carries any, and without when it carries none: a NAK to the
`LO` poll never goes to a waiting `SetLayout`. A change of connection state, and a poll while the
connection is down, forget every command waiting.

- A framed NAK to a control command now raises the ongoing `rejected-command:record` issue (or the
  command's) "<Name> rejected record with 55-F0-04-01-15-52-43-0D", with the audit outcome "record
  answered 55-F0-04-01-15-52-43-0D". The same command's ACK resolves it.
- A framed NAK to a poll raises nothing: it sets `Okay`, logs "<Name> rejected the read Get ST with
  <reply>" at Information, and writes "Get ST answered <reply>" (or `Get LO`) on the poll's audit
  entry.
- The bare `15 0D` NAK still raises the momentary `rejected-command` issue "The recorder rejected a
  command with 15-0D". It now takes the oldest command waiting, whose audit entry gets "a command
  answered 15-0D", so later replies still go to their own commands.
- A framed NAK with no command waiting is unchanged.

## Drivers that had their own rejection issues

The drivers in this section raised their own rejection issues, under their own keys, with their
own escalation. Those keys are gone, apart from `unacknowledged-command` on `TrippLitePdu` and
`ThorRf11IqPdu`, which stays for a command with no reply, and on `ThorRf11IqPdu` for a command
answered with an HTTP error status. A rejected control command raises
`rejected-command:<command>` as above. Each issue's Warning log line and Error event carry its
message, so they change with it. A rejected read that goes through `ReportReadRejected` is logged
at Information and adds no event.

### SonySimpleIpControl

An `A` answer of `FFFFFFFFFFFFFFFF` or `NNNNNNNNNNNNNNNN` to a control command used to raise the
momentary Minor issue `rejected-<CMD>`, such as `rejected-POWR`: "POWR command was rejected by the
TV" or "POWR command is not supported by this TV", with the Warning "POWR was rejected by the TV" or
"POWR is not supported by this TV". The third in a row escalated it to a Major ongoing issue, which
the command's `0000000000000000` answer or any change of connection state resolved. There was no
audit outcome.

- It now raises the ongoing issue `rejected-command:power` (or the command's), "<Name> rejected
  power with FFFFFFFFFFFFFFFF", and the action's audit entry gets "power answered
  FFFFFFFFFFFFFFFF". The commands are `power` (POWR), `input` (INPT), `volume` (VOLU), `mute`
  (AMUT), `video mute` (PMUT), `channel` (CHNN) and `remote button <button>` (IRCC).
- The `0000000000000000` answer to a later command with the same action and target resolves it. A
  change of connection state leaves it open.
- An `NNNNNNNNNNNNNNNN` answer with no command waiting raises the momentary `rejected-command`
  issue "<Name> rejected POWR with NNNNNNNNNNNNNNNN" in place of `rejected-POWR`.
- An answer no longer sets `Okay` before it's matched: a rejected control command raises its
  issue first. Other frames set `Okay` as before, and answers to enquiries are unchanged.

### BarcoPulse

An error reply other than -32001 used to raise the momentary Minor `rejected-request-<request>`
issue, "The projector rejected <request>: <reply>". After 3 rejections of that request it
escalated to a Major ongoing issue, which the next accepted answer to the same request resolved. The
audit entry got "<request> answered <reply>", and no error reply set `Okay`.

- An error to `system.poweron`, `system.poweroff`, a source change (`property.set
  image.window.main.source`) or `property.subscribe` now raises the ongoing issue
  `rejected-command:power`, `rejected-command:input` or `rejected-command:subscribe`, "<Name>
  rejected power with <reply>", and sets `Okay`. The audit entry gets "power answered <reply>".
  The accepted answer to a later power on or off, source change or subscribe resolves it. Reads
  and reconnects leave it open.
- An error to a `property.get` (a read, or the read again after a rejected power or source
  command) raises nothing. It sets `Okay`, logs "<Name> rejected the read property.get <property>
  with <reply>" at Information, and the audit entry gets "property.get <property> answered
  <reply>" as before.
- Error -32001 to a `property.get` now sets `Okay` too. `authenticate` refusals, error -32001
  (`access-permission-<request>`), `unmatched-error` and `unreadable-reply` are otherwise
  unchanged.

### PjLink

- `ERR1` to `POWR`, `INPT` or `AVMT` used to raise the momentary Minor `err1-<CMD>` issue "<CMD>
  was rejected as unsupported", escalating after 3, to a set and a query alike. To a set it now
  raises the ongoing issue `rejected-command:power`, `rejected-command:input` or
  `rejected-command:mute`, "<Name> rejected power with ERR1". To a query it raises nothing: it
  sets `Okay` and logs "<Name> rejected the read POWR ? with ERR1" at Information. The command is
  still polled.
- `ERR2` used to raise the momentary Minor `err2-<CMD>` issue "<CMD> was sent an out-of-range
  parameter", escalating after 3. To a set it now raises the ongoing `rejected-command:<command>`
  issue, "<Name> rejected speaker volume with ERR2", where the command is `power`, `input`, `mute`,
  `freeze`, `speaker volume` or `microphone volume`. To a query it raises nothing: it sets `Okay`
  and logs "<Name> rejected the read <CMD> ? with ERR2" at Information.
- Any answer for the mnemonic, an `OK` or a query's value, used to resolve `err1-<CMD>` and
  `err2-<CMD>`. Only the `OK` to a later set of the same command resolves
  `rejected-command:<command>`.
- For each mnemonic the driver keeps whether the last request sent was a query, and that
  request's trigger id. These issues and logs carry that trigger id, and the request's audit entry
  gets `Rejected`, "power answered ERR1" for a set or "<CMD> ? answered ERR2" for a query. A set
  and a query are told apart by that last request, so a set's error reads as a rejected query
  when a query of the same mnemonic went out after it: `SetFreeze` sends `FREZ ?` straight after
  its set, and a poll can follow a set before its reply.
- `ERR3`, and `ERR4` with its `projector-failure-<CMD>` issue, are unchanged.

### BoseCspSoIP

A NAK used to raise the ongoing `nak:<module>` issue, "The CSP rejected <command> with NAK <code>:
<meaning>", Major for codes 01 and 02 and Minor for the rest, with no audit outcome. The module's
next ACK or query reply resolved it.

- A NAK to a set now raises the ongoing issue `rejected-command:set level <name>`, `set mute
  <name>` or `set <name>` (a level, a mute or a selector, by the name the control was added with),
  "<Name> rejected set mute Lobby with NAK 01: no module has that name, or the name is a
  duplicate", Major for every code. The audit entry gets "set mute Lobby answered NAK 01: …". The
  ACK to a later set of the same command resolves it.
- NAK 01 to a query raises the ongoing Major `bad-control:<module>` issue, such as
  `bad-control:Lobby Gain`, "The CSP rejected the read of Lobby Gain (GA"Lobby Gain">1) with NAK
  01: no module has that name, or the name is a duplicate", under the query's trigger id, and lists
  the module in Missing Controls. The query's audit entry gets "GA"Lobby Gain">1 answered NAK 01:
  …". The module's next query reply, or the ACK to a set on it, resolves it.
- Any other NAK to a query raises nothing. It sets `Okay`, logs "<Name> rejected the read GA"Lobby
  Gain">1 with NAK 03: the value is out of range" at Information, and the audit entry gets
  "GA"Lobby Gain">1 answered NAK 03: …".
- A NAK no longer sets `Okay` before it's matched: its issue is raised first. A NAK with no command
  waiting still raises the momentary `untracked-nak` issue.

### QsysEcp

`control_read_only` and `core_read_only` used to raise the momentary Minor `read-only-control`
issue (`QsysEcp.ReadOnlyIssueKey`), "The Core rejected a change to a read-only control: <reply>",
escalating after 3, which any `cv` resolved. They left communication as it was, with no audit
outcome.

- A reply that names a control now raises the ongoing `rejected-command:set <control>` issue,
  "<Name> rejected set <control> with <reply>", and sets `Okay`. The set's audit entry gets "set
  <control> answered <reply>".
- The `cv` that answers a later `csp`, `css` or `csv` of that control (`SetLevel`,
  `SetAudioMute`, `SetValue` or `RecallPreset`) resolves it. A change-group `cv` with no set of
  that control waiting leaves it open.
- A reply that names no control, or an empty name (`control_read_only ""`), raises the momentary
  `rejected-command` issue "<Name> rejected a control set with <reply>" and sets `Okay`.
- A `bad_id` for a control with a set waiting forgets that set, so a later `cv` of that control
  doesn't resolve its `rejected-command:set <control>` issue.
- Sets waiting for their `cv` are forgotten on a change of connection state. An open issue stays.

### QsysQrc

An error reply used to raise the momentary Minor `rejected-request` issue
(`QsysQrc.RejectedIssueKey`), escalating after 3, which any accepted set resolved: "The Core
rejected Component.Set on <subject>: <reply>", "The Core rejected the status request: <reply>",
"The Core rejected <method> on <subject>: <reply>", or "The Core sent an error for no request it
was sent: <reply>". Every error reply set `Okay` before it was handled, unless the logon was
failing, and wrote the raw reply as the audit outcome.

- A `Component.Set` error other than 7 or 8 now raises the ongoing issue `rejected-command:set
  <control>`, or `rejected-command:recall snapshot <name> <n>` for `RecallSnapshot`, "<Name>
  rejected set Room.gain with <reply>". The audit entry gets "set Room.gain answered <reply>".
  That command's own accepted set resolves it.
- An error to `StatusGet`, or to another request such as a change-group request, raises nothing.
  It sets `Okay`, logs "<Name> rejected the read StatusGet with <reply>" (or "<method> on
  <subject>") at Information, and the audit entry gets "StatusGet answered <reply>".
- An error for no request waiting raises the momentary `rejected-command` issue "<Name> rejected a
  request no longer awaiting a reply with <reply>".
- Logon errors, error 10, `ChangeGroup.AddComponentControl` errors, error 7 or 8 to
  `Component.Set`, and `Component.GetComponents` errors are handled as before, with the raw reply as
  the audit outcome, except while the logon is failing.
- An error reply no longer sets `Okay` before it's handled: a rejected set raises its issue first.
  A refused logon raises the `login` issue first. Error 10 to the logon below `MaxLogonAttempts`
  goes through `RetryLogon`, which logs on again. An error to the logon sets `Okay` only when the
  logon isn't failing once it has been handled, so a logon refused with an error reply goes to
  Error without passing through `Okay`.
- While the logon is failing, an error reply to anything but the logon, other than error 10 to a
  request still waiting, used
  to raise the momentary `rejected-request` issue, or for `ChangeGroup.AddComponentControl` and
  `Component.Set` errors 7 and 8 the `bad-control:<name>` issue, and a `Component.GetComponents`
  error recorded the component-list failure. It now raises nothing, records no component-list
  failure and leaves communication as it is. It logs the Warning "The Core sent an error while the
  logon is failing: <reply>", and the audit entry gets the raw reply as before. A
  `Component.GetComponents` request answered this way is asked for again once the logon recovers,
  while a control name still needs the component list.

### BiampTtp

A `-ERR` used to raise the momentary Minor `error-reply` issue: "The Tesira returned <reply> to
<command>" for a set, preset recall or subscription, "The Tesira returned an error to <command>:
<reply>" for a read of a control's level, mute or range, and "The Tesira returned an error:
<reply>" with no command waiting. None had an audit outcome, and none set `Okay`.

- A `-ERR` to a level, mute or state set, or a preset recall, now raises the ongoing issue
  `rejected-command:set level Mixer 1` (or the command's), "<Name> rejected set level Mixer 1 with
  <reply>", and sets `Okay`. The audit entry gets "set level Mixer 1 answered <reply>". The `+OK`
  to a later set of the same command resolves it.
- A `-ERR` to a subscription, or to a read of a control's level, mute or range, raises nothing. It
  sets `Okay`, logs "<Name> rejected the read <command> with <reply>" at Information, and the audit
  entry gets "<command> answered <reply>". `-ERR ALREADY_SUBSCRIBED` is still logged at Verbose.
- A `-ERR` with no command waiting raises the momentary `rejected-command` issue "<Name> rejected a
  command no longer awaiting a reply with <reply>" and sets `Okay`.
- A `-ERR` to an identity read sets `Okay`, and is otherwise handled as before.
- A `-ERR` used to go to the oldest command or subscription waiting, whenever one was waiting. It
  now goes to it only when it was sent before the oldest keep-alive waiting and before any query
  a set, preset recall or subscription interrupted. Otherwise the keep-alive, then the query, gets
  it, as when no command is waiting.
- A subscription sent while a query is waiting now interrupts that query as a set does: the query
  is asked again, and its reply value is dropped. A reconnect forgets the query waiting and the
  query a command interrupted.

### ExtronSmp351

An `E` code to record, stop, pause or the chapter marker used to raise the momentary Minor
`error-reply` issue, "The SMP returned an error: E14 (Not valid for this configuration) to Esc
Y1RCDR", with the audit outcome "Esc Y1RCDR answered E14 (Not valid for this configuration)".

- It now raises the ongoing issue `rejected-command:record`, `stop`, `pause` or `marker`, "<Name>
  rejected record with E14 (Not valid for this configuration)", and the audit entry gets "record
  answered E14 (Not valid for this configuration)". The tagged reply to a later command of the same
  kind (`RcdrY1`, `RcdrY0`, `RcdrY2` or `RcdrB`) resolves it, then sets `Okay`. An accepted
  marker's `RcdrB` used to leave communication as it was.
- That `E` code no longer sets `Okay` before it's matched: the issue is raised first. An `E` code
  to verbose mode, a poll or a read, or with no command waiting, is unchanged.

### TrippLitePdu

An outlet command answered with an SNMP error status used to raise the momentary Minor
`unacknowledged-command` issue, "The power on command for outlet Load 1 was answered with error
status NoAccess (6), index 1", with no audit outcome.

- It now raises the ongoing issue `rejected-command:power outlet 1.1` (or `cycle outlet 1.1`),
  "<Name> rejected power outlet 1.1 with error status NoAccess (6), index 1", and sets `Okay`. The
  audit entry gets "power outlet 1.1 answered error status NoAccess (6), index 1". The target is
  `outlet <device index>.<outlet number>`, the index the command's OID writes. A later power on or
  off (or cycle) of that outlet that the unit accepts resolves it. Every accepted outlet command
  now sets `Okay`.
- An outlet command with no reply still raises the momentary `unacknowledged-command` issue, "The
  power on command for outlet Load 1 was not acknowledged".

### ThorRf11IqPdu

A command the RF11iQ answered with an HTTP error, or with a reply other than `Success!`, used to
raise the momentary Minor `unacknowledged-command` issue, "The power on command for outlet Output 6
was not acknowledged: HTTP 403" or "…: the reply was 'Error'", with no audit outcome.

- A 2xx answer with a reply other than `Success!` now raises the ongoing issue
  `rejected-command:power Output 6` (or `buzzer circuit <n>`, or `silence buzzer`), "<Name>
  rejected power Output 6 with 'Error'", and sets `Okay`. The audit entry gets "power Output 6
  answered 'Error'". The `Success!` reply to a later command with the same action and target
  resolves it. A reboot's off and on are both `power`. A `Success!` reply now sets `Okay`.
- An HTTP error status still raises the momentary `unacknowledged-command` issue, "The power on
  command for outlet Output 6 was not acknowledged: HTTP 403", and doesn't set `Okay`.
- A command with no reply still raises the momentary `unacknowledged-command` issue, "The power on
  command for outlet Output 6 was not acknowledged: no response".

### MagewellDirectorPlus

A command the Director answered with a non-2xx status used to raise the momentary Minor
`command-refused` issue, "The Director refused /V1.0/stream/actionById?id=1789241795392&start=true:
HTTP 403", with no audit outcome.

- It now raises the ongoing issue `rejected-command:<command>`, such as `rejected-command:stream
  1789241795392`, "<Name> rejected stream 1789241795392 with HTTP 403", and sets `Okay`. The audit
  entry gets "stream 1789241795392 answered HTTP 403". The commands are in [the other drivers'
  actions](#the-other-drivers-actions).
- A 2xx answer to a later command with the same action and target resolves it. A 2xx answer to a
  command now sets `Okay`, where it used to leave communication as it was.

## A rejected read sets Okay

On the drivers above, a rejected read or poll that goes through `ReportReadRejected` raises no
rejection issue and sets `Okay`. These
drivers also set `Okay` on these replies:

- `QsysEcp`: `bad_id`, `bad_command`, `bad_change_group_handle` and `too_many_change_groups`. A
  `bad_id` opens the Major `bad-control:<name>` issue, so after one the Core shows `Degraded` until
  that control reports a value, where it used to keep its previous state. `too_many_change_groups`
  opens the Major `change-groups` issue, so the Core shows `Degraded` while it's open.
- `CecDisplay`: a Feature Abort for the power poll (Give Device Power Status, 0x8F). It's still
  logged at Debug and raises nothing.

## BlustreamAmf41W and CasambiNetwork are unchanged

- `BlustreamAmf41W` still raises the momentary `rejected-command` issue "The switcher rejected a
  command with <reply>" for every `[FAIL]`. The *AMF41W API Document* RevA1 (`AMF41W API Document
  RevA1 2306202i.pdf`, pp.6–9) documents no reply to a command, and Blustream's control guides
  (`Controlling Blustream Products via TCP_IP.pdf` p.11, `Controlling Blustream Products via
  RS232.pdf` pp.6 and 8) show `[SUCCESS]` only for a matrix `OUTxxON`, without saying each command
  gets one reply, in order. So a `[FAIL]` isn't matched to a command.
- `CasambiNetwork` still raises the momentary `rejected-command` issue, with the reply and the last
  message sent, for `invalidValueType` or `invalidData`, and leaves communication as it is: Casambi's
  cloud sends those replies over the wire, not the gateway, and `Okay` waits for a gateway to be seen.

## Custom drivers

`LogBase` has a new `protected virtual void OnIssuesChanged()`, called on every issue change
before the `IssuesChanged` subscribers, even when there are none. `DeviceBase` overrides it to
show or clear `Degraded`, so a driver that overrides it calls `base.OnIssuesChanged()`.

`CameraBase.ClearPreset()` is now protected. It sets `LastRecalledPreset` to `NoActivePreset` and
fires `OnPresetCleared`, as a pan/tilt or zoom stop does.

# Migrating to the release where CommunicationState gained NotConnected, NotResponding and SendOnly

`CommunicationState` has three new values. They're appended, so the existing values keep their
integers, which `AVCoders.SignalR.SetTopBox` and other JSON consumers receive:

| Value | Integer | Meaning |
| --- | --- | --- |
| `Unknown` | 0 | Nothing heard from the device yet |
| `NotAttempted` | 1 | Disconnected on request |
| `Okay` | 2 | The device answered |
| `Error` | 3 | The protocol broke: a bad reply or checksum, a send that threw, a refused login |
| `NotConnected` | 4 | A connection is wanted but isn't up |
| `NotResponding` | 5 | The last 3 polls went unanswered; kept through a drop until a reply or a disconnect on request |
| `SendOnly` | 6 | A one-way device on a working connection |

A `switch` on `CommunicationState` needs arms for the new values, or its `default` arm takes
them. A connection that drops without being asked to now shows `NotConnected`, not `NotAttempted`,
`Unknown` or `Error`, and a device that stops answering polls shows `NotResponding`.

## Where the states come from

`DeviceBase` follows its communication client's `ConnectionState` from construction:

- Disconnected on request: `NotAttempted`.
- Disconnected, Connecting or Error, not on request: `NotConnected`, unless the device is
  `NotResponding`, which stays until a reply, a disconnect on request or `DeviceSendsResponses`
  turning false. `NotConnected` raises no issue; the client's own
  `connection` issue covers a connection that stays down.
- Connected: `Unknown` after `NotConnected`, `NotAttempted` or `SendOnly`, or `SendOnly` when
  `DeviceSendsResponses` is false.

Drivers no longer set `NotAttempted` in their constructors or handle a drop themselves, except
`CasambiNetwork` and its lights. `CiscoRoomOsVideoMatrix`, `Grandview`, `ServerEdgePdu` and `MagewellDirectorPlus`, which went to
`Error` when their connection failed, and the DSP drivers, `GlobalCacheContactClosure` and
`CasambiNetwork`, which went to `Unknown`, now show `NotConnected`.

`DeviceBase.HandleRequestedDisconnect` is renamed `FollowConnectionState`. A driver that
unsubscribed it to manage the state itself unsubscribes `FollowConnectionState` instead; the base
constructor has set the starting state from the client by then.

## A device that stops answering

A driver calls `PollSent()` once per poll and sets `Okay` on every reply it can read. With
`DeviceBase.MaxSilentPolls` (3) polls unanswered, the next `PollSent()` sets `NotResponding` and
raises the Critical `communication` issue "No reply to the last 3 polls". The next reply sets
`Okay` and resolves it. `PollSent()` counts nothing while the device is `NotConnected`,
`NotAttempted` or `Error`, or while `DeviceSendsResponses` is false.

`Okay`, `NotAttempted`, `Error`, the connection going down and `DeviceSendsResponses` turning
false start the count again. A reconnect the driver makes because the device went silent keeps
the count, so the device still reaches `NotResponding`: a custom driver calls
`ReconnectAfterSilence(client)` for it in place of `client.Reconnect()`, as `PjLink`, `QsysEcp`,
`QsysQrc`, `YamahaXmv` and `BiampTtp` do.

State changes are delivered outside `DeviceBase`'s lock, in the order they happened. A state set
from inside a `CommunicationStateHandlers` or `OnCommunicationStateChanged` handler is delivered
after that handler returns, not during it.

Every driver that polls and expects replies feeds this counter, in place of its own:

- `SonyVisca` no longer adds the `No reply to <bytes>` event or the Warning line after three
  silent polls. The per-command Debug line and the NoReply audit outcome remain.
- `CecAudioSystem` and `AppleTvCec` lose `MaxUnansweredPolls`.
- `PjLink` loses its `banner` issue: polls while no banner has arrived count as unanswered.
- `QsysEcp`, `QsysQrc` and `YamahaXmv` still reconnect after three unanswered status or run-mode
  queries, and show `NotResponding` where they showed `Error`.

`ExtronSisMatrix` (with `ExtronDtpCpxx`, `ExtronDtp2Cp82`, `ExtronIn16Xx`, `ExtronIn18Xx` and
`ExtronSw`), `CiscoRoomOs`, `ExtronAnnotator401`, `ExtronAnnotator401VideoMatrix` and
`ExtronSharelinkPro` set `Okay` on a reply, no longer when a command is sent. A custom driver
that sets `Okay` on send never reaches `NotResponding`.

## Errors say why

The `communication` issue for `Error` or `NotResponding` carries the reason in place of
"Device communication error". In a custom driver:

- `ReportCommunicationError(reason)` sets `Error` with `reason` as the issue's text. Setting
  `CommunicationState = CommunicationState.Error` still works and says "Device communication
  error".
- `ReportCommunicationError(reason, issueKey)` sets `Error` and raises the Critical issue under
  the driver's own key in place of `communication`, so a refused login is one issue, not two. The
  driver resolves that key when it recovers. `QsysEcp` and `QsysQrc` (`login`), `PjLink`
  (`password`) and `CasambiNetwork` (`login`, `session`, `api-key`, `wire` and `gateway`) no
  longer raise a `communication` issue as well as their own.

## Rejected commands

A device rejecting a command is no longer a communication fault: the state stays `Okay`, the
momentary `rejected-command` issue is raised, and the action's audit entry is marked Rejected.
`SonyVisca`, `LGCommercial`, `SamsungMdc`, `BlustreamAmf41W` and `LumensLc300` used to set
`Error` on a rejection. A custom driver calls `ReportRejected(triggerId, rejectedBy, command,
reply)`, which raises the issue `<rejectedBy> rejected <command> with <reply>`.

## DeviceSendsResponses is on DeviceBase

`DeviceSendsResponses` moved from `CameraBase` to `DeviceBase`, so every device has it. While
it is false, the device shows `SendOnly` while connected, and neither a reply nor silence sets
`Okay` or `NotResponding`, and polls aren't counted. `SonyVisca`, `AverVisca`,
`MotoluxBlindTransmitter` and `ScreenTechnicsConnect` used to report `Okay` as each command was
sent, and `NovaStarH5`, `SonyRest` and `SonySerialControl` stayed `NotAttempted`.

Only drivers that can work without replies let it be set. `CameraBase` keeps its public setter,
so `new AverVisca(client, "Cam", presets) { DeviceSendsResponses = false }` still compiles.
`CecDisplay`, `CecAudioSystem` and `AppleTvCec` set it false and don't poll when `pollTime` is 0
or less; `CecDisplay` used to start its poll worker with it anyway. `MotoluxBlindTransmitter`,
`NovaStarH5`, `SonyRest`, `SonySerialControl`, `LumensCL510` and `LumensCL511` are always
false. Setting it true on a Lumens camera logs a warning and leaves the
communication state as it is.

## CecAudioSystem extends DeviceBase

`CecAudioSystem` derives from `DeviceBase` instead of `VolumeControl`, as `Display` does below.
Its volume is `soundbar.Audio`:

```csharp
// Before
List<VolumeControl> levels = [soundbar];

// After
List<VolumeControl> levels = [soundbar.Audio];
```

`Type`, `SaveLevel` and `RestoreLevel` are on `Audio` only. The soundbar keeps its volume, mute,
power and communication members, and matches `DeviceBase` in type checks, with the same
consequences listed for `Display`. `Display.Audio` and `CecAudioSystem.Audio` are each a
`ForwardingVolumeControl` (`AVCoders.Core`), which sends level and mute commands to the
`IVolumeCommands` it wraps.

## Removed public members

| Removed | Use instead |
| --- | --- |
| `CecAudioSystem.MaxUnansweredPolls`, `AppleTvCec.MaxUnansweredPolls` | `DeviceBase.MaxSilentPolls` |
| `PjLink.BannerIssueKey`, `PjLink.MissedBannerReconnectLimit` | The `communication` issue |
| `DeviceBase.HandleRequestedDisconnect` (protected) | `FollowConnectionState` |
| `CecAudioSystem.Type`, `SaveLevel()`, `RestoreLevel()` | The same members on `CecAudioSystem.Audio` |
| `GlobalCacheContactClosure.RejectedIssueKey` | `DeviceBase.RejectedCommandIssueKey`, the same `rejected-command` |
| `NavDeviceBase.CommunicationState`, `NavDeviceBase.CommunicationStateHandlers` | None: nothing set them, so they always read `Unknown` |

`YamahaXmv.RejectedCommandIssueKey` still compiles: it's now `DeviceBase.RejectedCommandIssueKey`,
with the same value.

# Migrating to the release where Display extends DeviceBase

`Display` derives from `DeviceBase` instead of `VolumeControl`, so a display is no longer a
`VolumeControl`. Its volume is `display.Audio`, a `VolumeControl` whose level and mute commands,
`SupportsLevel` and `SupportsMute` go to the display's.

```csharp
// Before
List<VolumeControl> levels = [display];
display.SaveLevel();
display.RestoreLevel();

// After
List<VolumeControl> levels = [display.Audio];
display.Audio.SaveLevel();
display.Audio.RestoreLevel();
```

`Type`, `SaveLevel` and `RestoreLevel` are on `display.Audio` only. The display keeps `Volume`,
`MuteState`, `AudioMute`, `VolumeLevelHandlers`, `MuteStateHandlers`, `OnVolumeChanged`,
`OnMuteStateChanged`, `SupportsLevel`, `SupportsMute` and its volume and mute methods, which read
and change the same state as `display.Audio`.

A display now matches `DeviceBase` in type checks and patterns. A `switch` with a `Display` arm
after a `DeviceBase` arm no longer compiles (CS8510 or CS8120): move the `Display` arm above it,
or delete it when it does the same as the `DeviceBase` arm. An `if`/`else` chain that tests
`is DeviceBase` first now takes that branch for displays. Code compiled against the old `Display`
needs rebuilding against this release.

# Migrating to the release where CecDisplay claims active source before standby

`CecDisplay` takes a required `sourcePhysicalAddress` argument after `name`: a function that
returns the source's 2-byte CEC physical address. Power-off broadcasts Active Source with that
address, then sends Standby to the TV, in place of the Power Off key. A reported power status of
`02` (in transition to on) now reads as Off.

```csharp
// Before
var display = new CecDisplay(cecStream, "Display");

// After
var cecStream = new CrestronCecStream(decoder.HdmiOut.StreamCec, "Display CEC");
var display = new CecDisplay(cecStream, "Display", () => cecStream.PhysicalAddress);
```

`CrestronCecStream.PhysicalAddress` (AVCoders.Crestron.CommunicationClients) reads the address
from the Crestron CEC object on every call. It returns an empty array while the address is
unknown; `CecDisplay` then sends Standby without claiming active source and adds an Error event.

# Migrating to the release where Fader gained a FaderCurve

The `convertLogarithmicToLinear` constructor argument on `Fader` is gone. It never worked and
every caller passed `false`. The constructor now takes an optional `FaderCurve`, defaulting to
`FaderCurve.Linear`, which keeps the existing curve.

```csharp
// Before
public class MyGain(VolumeLevelHandler handler) : Fader(handler, false);

// After
public class MyGain(VolumeLevelHandler handler) : Fader(handler);
```

Positional callers that passed the trailing `bool` must drop it. Packages compiled against the
old constructor (e.g. `AVCoders.Conference`) need rebuilding against this release.

`BiampTtp` takes an optional `faderCurve` constructor argument. `FaderCurve.Perceptual` spreads
1-100% evenly across the top 60 dB of each level block's range (or the whole range, if the
block's min/max are 60 dB or less apart), with 0% at the block's minimum.

# Migrating to the release where Fader rounds reported levels

Converting a reported dB level to a percentage now rounds instead of truncating, so a level
can report 1% higher than before. Truncation made single-precision replies such as
-55.200001 dB read one percent low, which stalled 1% `LevelUp` and made `LevelDown` skip.
No code changes are needed.

# Migrating to the release where DeviceSendsResponses became a property

The `deviceSendsResponses` constructor argument on `SonyVisca` and `AverVisca` (present in
the 2026.8 and 2026.9 packages) is gone. The flag is now a settable `DeviceSendsResponses`
property on `CameraBase`, so it can be changed after construction and read on any camera.

```csharp
// Before
var camera = new AverVisca(client, "Cam", presets, deviceSendsResponses: false);

// After
var camera = new AverVisca(client, "Cam", presets) { DeviceSendsResponses = false };
```

Positional callers that passed the trailing `bool` must drop it. `LumensCL511` reports
`false` from construction because it never reads replies.

# Migrating to the release where SyncStatus moved to AVCoders.Core

`SyncStatus` and its supporting types (`AVEndpointType`, `HdcpStatus`, `SyncInfoHandler`,
`AddressChangeHandler`) moved from the `AVCoders.Matrix` package/namespace to
`AVCoders.Core`, so non-matrix drivers (starting with the Cisco RoomOS codec's video
connectors) can expose sync status without depending on the matrix package. The types
themselves are unchanged.

If your program references any of these types, change `using AVCoders.Matrix;` to
`using AVCoders.Core;` in those files (files using both namespaces need no change).

# Migrating to the Issues release (ActiveErrors removed)

This release replaces the `ActiveError` system on `LogBase` with an issue/incident model.
An issue has a status — **Ongoing** (affecting the device now, until the driver resolves
it), **Momentary** (a one-off incident, instantly historical) or **Resolved** (a recovered
ongoing issue, kept as history) — plus a severity (`Minor`/`Major`/`Critical`) and a
stable `Id` for correlating with external systems such as ticketing. The momentary TTL
and its expiry timer are gone: momentary issues are recorded permanently (coalesced per
key with an occurrence count) instead of appearing for 30 seconds and vanishing.

| Before                                     | After                                                          |
| ------------------------------------------ | -------------------------------------------------------------- |
| `RaisePersistentError(key, msg)`           | `RaiseOngoingIssue(key, msg, severity = Major)`                |
| `ClearPersistentError(key)`                | `ResolveIssue(key)` (entry stays, with `Status == Resolved`)   |
| `RaiseMomentaryError(msg, ttl, key)`       | `RaiseMomentaryIssue(msg, key, severity = Minor, escalateAfter)` — no TTL |
| `ActiveErrors`                             | `GetOngoingIssues()` (current) / `GetIssues()` (full history)  |
| `ActiveErrorsChanged`                      | `IssuesChanged` (adds `ChangedIssue` + `IssueChangeKind`)      |
| `ActiveError` / `ErrorPersistence`         | `Issue` / `IssueStatus` (+ `IssueSeverity`)                    |
| `SetActiveErrorLimit(s)`                   | `SetIssueLimit(s)`                                             |
| `DefaultMomentaryErrorTtl`                 | *(removed — momentary issues no longer expire)*                |

New in the same release:

- **Escalation:** `RaiseMomentaryIssue(..., escalateAfter: n)` raises an ongoing issue
  after `n` consecutive momentary raises of the key; `ResolveIssue(key)` on a successful
  response resolves it and resets the count.
- **Auto-registration:** every `LogBase` now registers itself with `LogBaseRegistry` on
  construction (previously opt-in and unused). `LogBaseRegistry.GetOngoingIssues()` and
  `LogBaseRegistry.OngoingIssuesChanged` provide the aggregate dashboard view. Transiently
  created `LogBase` objects must call `LogBaseRegistry.Deregister` on teardown to avoid
  being rooted for the process lifetime.

The historical `Errors`/`LogException` and `Events` buffers are unchanged.

# Migrating from 2026.6.527 or earlier (Serilog era) to the MEL release

This release removes the library's hard dependency on Serilog. All `AVCoders.*` packages
now log through the `Microsoft.Extensions.Logging` (MEL) abstraction instead of Serilog's
static `Log` facade. This guide covers upgrading a consuming program from build
**2026.6.527** (or any earlier Serilog-era build). The MEL changes first ship in build
**2026.6.528**; every later build includes them.

> **The one thing you cannot skip:** if your program does not set `LogBase.LoggerFactory`
> at startup, every device driver logs to `NullLoggerFactory` — **all device logging
> silently disappears**. Nothing throws; the logs are just gone.

## Required changes

### 1. Wire up the logger factory at startup

Previously the packages logged through Serilog's static `Log.Logger`, so configuring
Serilog was enough. Now you must hand the library a logger factory once, before creating
any devices.

Keeping Serilog as your sink (the usual case — add the `Serilog.Extensions.Logging`
package):

```csharp
using Serilog;
using Serilog.Extensions.Logging;
using AVCoders.Core;

Log.Logger = new LoggerConfiguration()
    .Enrich.FromLogContext()      // surfaces the Class/InstanceName/Method scope properties
    .WriteTo.Console()
    .CreateLogger();

LogBase.LoggerFactory = new SerilogLoggerFactory(Log.Logger);
```

Or any other MEL provider:

```csharp
LogBase.LoggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
```

Your existing Serilog configuration (sinks, minimum levels, enrichers, `appsettings`
integration) is otherwise unchanged.

### 2. Add a Serilog package reference if you relied on the transitive one

`AVCoders.Core` 2026.6.527 and earlier pulled in `Serilog 4.3.0` transitively. That reference is gone.
If your program uses Serilog APIs but never referenced the package directly, it will stop
compiling — add explicit references:

```xml
<PackageReference Include="Serilog" Version="4.3.0" />
<PackageReference Include="Serilog.Extensions.Logging" Version="8.0.0" />
```

## If you wrote custom drivers (subclasses of LogBase / DeviceBase / drivers)

Custom drivers previously called Serilog's static `Log.Debug(...)` etc. directly. Those
calls still compile (against your own Serilog reference) and still write to your Serilog
pipeline, **but** they bypass MEL, so the per-instance context (`Class`, `InstanceName`,
`InstanceUid`, `Method`) pushed by `PushProperties` may no longer be attached to them.

Switch to the new protected helpers inherited from `LogBase`, which log through the
instance's MEL logger with full context:

| Before (Serilog static)       | After (inherited from `LogBase`)           |
| ----------------------------- | ------------------------------------------ |
| `Log.Verbose("...")`          | `LogVerbose("...")`                        |
| `Log.Debug("...")`            | `LogDebug("...")`                          |
| `Log.Information("...")`      | `LogInformation("...")`                    |
| `Log.Warning("...")`          | `LogWarning("...")`                        |
| `Log.Error("...")`            | `LogError("...")`                          |
| `Log.Error(ex, "...")`        | `LogError(ex, "...")`                      |

Message templates (`"{Property}"` placeholders) work exactly as before — MEL and Serilog
share the template syntax.

Also note:

- `PushProperties()` now defaults its method name via `[CallerMemberName]` — the explicit
  `PushProperties("MethodName")` argument is only needed to override, and
  `PushProperties(null)` suppresses the Method property. Existing calls keep working.
- Wrap driver work in `using (PushProperties())` as before; the scope flows to every
  `Log*` call inside the block.

## What you get for free after migrating

- **Tracing:** each `PushProperties` block emits an OpenTelemetry-compatible span under
  the `ActivitySource` name `"AVCoders.Core"` (`LogBase.ActivitySourceName`). Opt in with
  `.WithTracing(t => t.AddSource(LogBase.ActivitySourceName))`; zero cost when no listener
  is registered.
- **State-change events:** `DeviceBase.OnCommunicationStateChanged` and matching
  `On*Changed` C# events on `VolumeControl`, `Display` and the Cisco conference drivers,
  alongside the existing handler delegates.
- **No framework lock-in:** `AVCoders.Core`'s only logging dependency is
  `Microsoft.Extensions.Logging.Abstractions`.

## Versioning note

Package versions are date-based (`YYYY.MM.X`) and do **not** signal breaking changes.
Pin your current reference (`2026.6.527` or earlier) until you have applied step 1 above;
upgrading without it produces a program that runs normally but logs nothing from any device.

## Checklist

- [ ] Add `Serilog.Extensions.Logging` (or another MEL provider) to the program
- [ ] Add explicit `Serilog` reference if it was only transitive
- [ ] Set `LogBase.LoggerFactory` once at startup, before any device is constructed
- [ ] Confirm `.Enrich.FromLogContext()` is in the Serilog configuration
- [ ] Custom drivers: replace static `Log.*` calls with inherited `Log*` helpers
- [ ] Run the program and verify device logs appear with `Class`/`InstanceName` properties
