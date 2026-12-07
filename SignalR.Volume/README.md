# AVCoders.SignalR.Volume

SignalR hub and bridge for AV Coders volume controls. Part of the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.SignalR.Volume
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.SignalR.Volume). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## What's inside

- `IVolumeHub`
- `VolumeUiSignalR` - indexed level and mute over a list of `VolumeControl`
  - When it registers the `VolumeManager` with the hub, it sends the group the list of volume controls, as `JoinGroup` does. A UI that joined the group before registration gets its starting state this way.
- `VolumeManager`
