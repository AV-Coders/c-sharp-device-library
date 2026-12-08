# AVCoders.Motor

Screen, blind and shade motor drivers for the [AV Coders device library](https://github.com/AV-Coders/c-sharp-device-library). Built on `AVCoders.Core`. Targets **.NET 8.0 and .NET 10.0**.

## Install

```bash
dotnet add package AVCoders.Motor
```

Published to [nuget.org](https://www.nuget.org/packages/AVCoders.Motor). See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for details.

## Drivers

- `ScreenTechnicsConnect` — a command sent while disconnected goes out 500 ms after the connection opens, without holding up the connection event
  - The Screen Technics IP Connect protocol document (§14, §16) says to connect, send the command and immediately disconnect. The driver connects for each command and closes the connection `moveSeconds` after the last one. Its communication state ignores those planned disconnects and connects, so `Okay` stays `Okay` between moves.
  - It shows `Unknown` until the module acknowledges a command. The acknowledgement is the command number plus 100, followed by two fields this driver doesn't read; what they mean is unverified (`  133,    1,    1` for `33 1`). An acknowledgement of a command the driver sent within the last `ReplyTimeout` (5 s) sets `Okay`. Other replies change nothing, including the `9999` status change. A reply split across reads is read once its line ends.
  - A connect that fails shows `NotConnected` for the rest of that move. A command still waiting for the connection when its move ends is dropped. The driver then sets `Error` and raises the Critical `communication` issue "The command 33 1 was not sent." followed by the connection's reason. A failed connect on a later move keeps the `Error`, and the next acknowledgement clears it.
  - A command with no acknowledgement within 5 s is a missed reply, written onto its press's audit entry as a `NoReply` outcome. The 3rd missed reply in a row, across moves, sets `NotResponding` with the Critical `communication` issue "No reply to the last 3 commands", and the next acknowledgement clears it.
  - The module stops, rather than reverses, a screen sent the opposite direction mid-move. So `Raise` or `Lower` while `CurrentMoveAction` is the other direction sends Stop, then the new direction 1 s later (a pause the driver chose). `CurrentMoveAction` takes the new direction at once. During that second, `Raise` or `Lower` in the pending direction sends nothing and leaves the move pending, `Stop` cancels it, and the other direction starts a new reversal. Outside a reversal, a command in the current direction, or any command while `CurrentMoveAction` is `None`, is sent alone.
  - `CurrentMoveAction` returns to `None` on `Stop`, or `moveSeconds` after the last command sent, when the driver closes the connection. A reversed move keeps the connection open for its full `moveSeconds`, and a second reversal within that time also sends Stop first.
- `Grandview`
- `MotoluxBlindTransmitter`
- `BondDevice`, `BondGroup`
  - `BondBridge` takes an optional name (default `Bond Bridge`) and shows the bridge's firmware, model, Bond ID and uptime as details, from the `/v2/sys/version` poll every 85 s. An HTTP 404, 405 or 501 reply shows every value as `Not supported: ` and the raw reply, with no issue. Any other failed or unreadable reply, or one with no `fw_ver`, is a miss: the third in a row raises the minor `version-read` issue with the last reply, and the next good reply resolves it. A missing model, Bond ID or uptime shows `Not supported: no "<property>" in the version reply`, with no issue, and logs the reply body once

## Usage

Drivers derive from `Motor` and talk to hardware through a transport from `AVCoders.CommunicationClients`. See the [repository README](https://github.com/AV-Coders/c-sharp-device-library) for full wiring, logging and tracing setup.
