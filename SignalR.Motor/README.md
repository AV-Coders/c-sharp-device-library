# AVCoders.SignalR.Motor

SignalR hub and bridge for AV Coders motors: raise, lower and the move in progress. Part of the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.SignalR.Motor
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.SignalR.Motor). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## What's inside

- `IMotorHub` / `MotorHub`
- `MotorUiSignalR` - registers a `MotorManager` with the hub and rebroadcasts its move action
  - When it registers the `MotorManager` with the hub, it sends the group what `JoinGroup` sends: the move action. A UI that joined the group before registration gets its starting state this way.
- `MotorManager` - wraps an `AVCoders.Motor.Motor` (for example `ScreenTechnicsConnect`)

## Contract

Hub path convention: `/hubs/motor`. UIs join a group by the manager's name, the same way as the source hub.

Client to server (`MotorHub`):

| Method | Notes |
| --- | --- |
| `JoinGroup(string groupName)` | Pushes `OnMoveActionChanged` to the caller. |
| `GetGroups()` | Registered group names. |
| `Raise(string group)` / `Lower(string group)` | Forwarded to the wrapped motor. |

A call for an unknown group is dropped, and is reported as an ongoing `unknown-group:<group>` issue on `MotorHub.Connections`: see the `AVCoders.SignalR.Connections` README.

Server to client (`IMotorHub`):

| Method | Notes |
| --- | --- |
| `OnMoveActionChanged(RelayAction action)` | Sent on join, on registration and whenever the motor's `CurrentMoveAction` changes. |

`RelayAction` is sent as an integer: 0 None, 1 Raise, 2 Lower.

Commands are fire-and-forget: the hub returns as soon as the work is queued, and the new state comes back through `OnMoveActionChanged`.

## Usage

```csharp
// Program / control-system startup
new MotorUiSignalR(new MotorManager(projectorScreen), SignalRProgram.MotorHubContext!);
```

```csharp
// Web host
app.MapHub<MotorHub>("/hubs/motor");
```
