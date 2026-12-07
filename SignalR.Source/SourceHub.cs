using System.Collections.Concurrent;
using AVCoders.Core;
using AVCoders.SignalR.Connections;
using Microsoft.Extensions.Logging;

namespace AVCoders.SignalR.Source;

// SignalR only dispatches public instance methods, so hub methods must stay instance
// methods even when they touch no instance state - making them static breaks client calls.
#pragma warning disable S2325 // Methods should be static
public class SourceHub() : GroupHub<ISourceHub>(Connections)
{
    private static readonly ConcurrentDictionary<string, SourceManager> SourceManagers = new();

    public static HubConnections Connections { get; } = new(nameof(SourceHub));

    // Resolved per use so the hub honours whatever LogBase.LoggerFactory consumers set at
    // startup, regardless of when this type is first touched. CreateLogger caches per category.
    private static ILogger Logger => LogBase.LoggerFactory.CreateLogger<SourceHub>();

    public static void RegisterSourceManager(string groupName, SourceManager sourceManager)
    {
        SourceManagers[groupName] = sourceManager;
        Connections.Register(groupName);
    }

    public async Task JoinGroup(string groupName)
    {
        await AddToGroup(groupName);
        if (!SourceManagers.TryGetValue(groupName, out var sourceManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        await SendSnapshot(Clients.Caller, sourceManager);
    }

    internal static async Task SendSnapshot(ISourceHub client, SourceManager sourceManager)
    {
        await client.UpdateSourceList(sourceManager.Sources);
        var index = sourceManager.Sources.FindIndex(s => s.SourceId == sourceManager.CurrentSource);
        if (index != -1)
        {
            await client.UpdateSourceIndex(index);
        }
    }

    public void SelectSource(string groupName, int sourceIndex)
    {
        if (!SourceManagers.TryGetValue(groupName, out var sourceManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        Dispatch(groupName, "SelectSource", () =>
        {
            Logger.LogTrace("Selecting source {Index} for group {Group}", sourceIndex, groupName);
            sourceManager.SetCurrentSource(sourceIndex);
        });
    }

    public List<string> GetGroups() => SourceManagers.Keys.ToList();

    // Commands are fire-and-forget: the hub method returns immediately so the client
    // gets a fast ack, the device work runs off the SignalR dispatch thread, and the
    // resulting state is pushed back via the ISourceHub callbacks. Any exception is
    // logged here rather than lost on an unobserved Task.
    private void Dispatch(string groupName, string methodName, Action work)
    {
        ReportInvocation(methodName);
        _ = Task.Run(() =>
        {
            using (Logger.BeginScope(new Dictionary<string, object?>
                   {
                       ["Class"] = nameof(SourceHub),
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
