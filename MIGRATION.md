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
`ScreenTechnicsConnect`, `NovaStarH5`, `SonyRest`, `SonySerialControl`, `LumensCL510` and
`LumensCL511` are always false. Setting it true on a Lumens camera logs a warning and leaves the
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
