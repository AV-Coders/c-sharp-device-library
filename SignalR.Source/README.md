# AVCoders.SignalR.Source

SignalR hub and source definitions for AV routing UIs. Part of the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.SignalR.Source
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.SignalR.Source). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## What's inside

- `ISourceHub` / `SourceHub`
- `SourceDefinition` - name, subtitle, icon, connected state and preview URL
- `SourceUiSignalR` and `SourceManager`
  - When `SourceUiSignalR` registers the manager with the hub, it sends the group what `JoinGroup` sends: the source list, then the selected source index when the current source is in the list. A UI that joined the group before registration gets its starting state this way.
