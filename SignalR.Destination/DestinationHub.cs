using System.Collections.Concurrent;
using AVCoders.Core;
using AVCoders.SignalR.Connections;
using Microsoft.Extensions.Logging;

namespace AVCoders.SignalR.Destination;

// SignalR only dispatches public instance methods, so hub methods must stay instance
// methods even when they touch no instance state - making them static breaks client calls.
#pragma warning disable S2325 // Methods should be static
public class DestinationHub() : GroupHub<IDestinationHub>(Connections)
{
    private static readonly ConcurrentDictionary<string, DestinationManager> DestinationManagers = new();

    public static HubConnections Connections { get; } = new(nameof(DestinationHub));

    // Resolved per use so the hub honours whatever LogBase.LoggerFactory consumers set at
    // startup, regardless of when this type is first touched. CreateLogger caches per category.
    private static ILogger Logger => LogBase.LoggerFactory.CreateLogger<DestinationHub>();

    public static void RegisterDestinationManager(string groupName, DestinationManager destinationManager)
    {
        DestinationManagers[groupName] = destinationManager;
        Connections.Register(groupName);
    }

    public List<string> GetGroups() => DestinationManagers.Keys.ToList();

    public async Task JoinGroup(string groupName)
    {
        await AddToGroup(groupName);
        if (!DestinationManagers.TryGetValue(groupName, out var destinationManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        await SendSnapshot(Clients.Caller, destinationManager);
    }

    internal static async Task SendSnapshot(IDestinationHub client, DestinationManager destinationManager)
    {
        await client.OnDestinationChanged(destinationManager.Snapshot);
    }

    public void RouteSource(string groupName, string sourceId)
    {
        if (!DestinationManagers.TryGetValue(groupName, out var destinationManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        Dispatch(groupName, "RouteSource", () =>
        {
            Logger.LogTrace("Routing source {SourceId} to destination {Group}", sourceId, groupName);
            destinationManager.RouteSource(sourceId);
        });
    }

    public void SetVideoMute(string groupName, bool muted)
    {
        if (!DestinationManagers.TryGetValue(groupName, out var destinationManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        Dispatch(groupName, "SetVideoMute", () =>
        {
            Logger.LogTrace("Setting video mute on destination {Group} to {Muted}", groupName, muted);
            destinationManager.SetVideoMute(muted);
        });
    }

    // Commands are fire-and-forget: the hub method returns immediately so the client
    // gets a fast ack, the device work runs off the SignalR dispatch thread, and the
    // resulting state is pushed back via the IDestinationHub callbacks. Any exception
    // is logged here rather than lost on an unobserved Task.
    private void Dispatch(string groupName, string methodName, Action work)
    {
        ReportInvocation(methodName);
        _ = Task.Run(() =>
        {
            using (Logger.BeginScope(new Dictionary<string, object?>
                   {
                       ["Class"] = nameof(DestinationHub),
                       [LogBase.MethodProperty] = methodName,
                       [LogBase.ActorProperty] = Actor.Current?.ToString(),
                       [LogBase.TriggerIdProperty] = Trigger.Id
                   }))
            {
                try
                {
                    work();
                }
                catch (Exception e)
                {
                    Logger.LogError(e, "{Method} failed for group {Group}", methodName, groupName);
                }
            }
        });
    }
}
