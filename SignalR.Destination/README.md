# AVCoders.SignalR.Destination

SignalR hub and destination definitions for AV routing UIs. Part of the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.SignalR.Destination
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.SignalR.Destination). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## What's inside

- `IDestinationHub`
- `DestinationDefinition` - name, id, icon, routed source and video mute state
- `DestinationUiSignalR` and `DestinationManager`
  - When `DestinationUiSignalR` registers the manager with the hub, it sends the group the current `DestinationDefinition`, as `JoinGroup` does. A UI that joined the group before registration gets its starting state this way.
