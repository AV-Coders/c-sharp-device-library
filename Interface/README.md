# AVCoders.Interface

Touch panel and smart-home interface drivers for the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Built on `AVCoders.Core`. Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.Interface
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.Interface). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## Drivers

- `GlobalCacheContactClosure`: Global Cache iTach contact-closure relays (IP2CC and others on the TCP API, port 4998). `Close(relay)` and `Open(relay)` hand `setstate` to the client whether or not it is connected. On every connect it asks each relay's state with `getstate`, then sets each relay the program has commanded to the last state the program commanded, including a command made while the client was not connected. Each `state` reply shows as a `Relay <module>:<relay>` Detail (`Closed`, `Open`, or the value as received). An `ERR_` or `unknowncommand` reply to a `setstate` raises the ongoing `rejected-command:set relay <module>:<relay>` issue, "<name> rejected set relay 1:4 with ERR_1:4,003", Major unless the room program sets another severity for `GlobalCacheContactClosure.SetRelayAction` ("set relay"), and the action's audit entry gets `Rejected`, "set relay 1:4 answered ERR_1:4,003". The `state` reply to a later `setstate` of the same relay resolves it; a `state` reply to a `getstate`, or a set of another relay, leaves it open. While it's Major or Critical, communication shows `Degraded`. The same reply to a `getstate` raises nothing: it sets communication to `Okay`, is logged at Information and writes `Rejected`, "getstate,1:4 answered <reply>", on the read's audit entry. Momentary Minor issues: `unanswered-command` for a command with no reply within 5 s; `unreadable-reply` for a line it can't read, or for more than 1024 characters with no line end, shown escaped
- `TybaTurn2`

## Usage

Drivers talk to hardware through a transport from `AVCoders.CommunicationClients`. See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for full wiring, logging and tracing setup.
