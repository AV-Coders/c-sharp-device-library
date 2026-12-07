using System.Collections.Concurrent;
using AVCoders.Core;
using AVCoders.SignalR.Connections;
using Microsoft.Extensions.Logging;

namespace AVCoders.SignalR.Motor;

// SignalR only dispatches public instance methods, so hub methods must stay instance
// methods even when they touch no instance state - making them static breaks client calls.
#pragma warning disable S2325 // Methods should be static
public class MotorHub() : GroupHub<IMotorHub>(Connections)
{
    private static readonly ConcurrentDictionary<string, MotorManager> MotorManagers = new();

    public static HubConnections Connections { get; } = new(nameof(MotorHub));

    // Resolved per use so the hub honours whatever LogBase.LoggerFactory consumers set at
    // startup, regardless of when this type is first touched. CreateLogger caches per category.
    private static ILogger Logger => LogBase.LoggerFactory.CreateLogger<MotorHub>();

    public static void RegisterMotorManager(string groupName, MotorManager motorManager)
    {
        MotorManagers[groupName] = motorManager;
        Connections.Register(groupName);
    }

    public List<string> GetGroups() => MotorManagers.Keys.ToList();

    public async Task JoinGroup(string groupName)
    {
        await AddToGroup(groupName);
        if (!MotorManagers.TryGetValue(groupName, out var motorManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        await SendSnapshot(Clients.Caller, motorManager);
    }

    internal static async Task SendSnapshot(IMotorHub client, MotorManager motorManager)
    {
        await client.OnMoveActionChanged(motorManager.CurrentMoveAction);
    }

    public void Raise(string groupName) => InvokeMotorAction(groupName, "Raise", m => m.Raise());
    public void Lower(string groupName) => InvokeMotorAction(groupName, "Lower", m => m.Lower());

    // Commands are fire-and-forget: the hub method returns immediately so the client
    // gets a fast ack, the device work runs off the SignalR dispatch thread, and the
    // resulting state is pushed back via the IMotorHub callbacks. Any exception is
    // logged here rather than lost on an unobserved Task.
    private void InvokeMotorAction(string groupName, string methodName, Action<MotorManager> action)
    {
        if (!MotorManagers.TryGetValue(groupName, out var motorManager))
        {
            ReportUnknownGroup(groupName, methodName);
            return;
        }

        ReportInvocation(methodName);
        _ = Task.Run(() =>
        {
            using (Logger.BeginScope(new Dictionary<string, object?>
                   {
                       ["Class"] = nameof(MotorHub),
                       [LogBase.MethodProperty] = methodName,
                       [LogBase.ActorProperty] = Actor.Current?.ToString(),
                       [LogBase.TriggerIdProperty] = Trigger.Id
                   }))
            {
                try
                {
                    Logger.LogTrace("{MethodName} on motor {Group}", methodName, groupName);
                    action(motorManager);
                }
                catch (Exception e)
                {
                    Logger.LogError(e, "{MethodName} failed on motor {Group}", methodName, groupName);
                }
            }
        });
    }
}
