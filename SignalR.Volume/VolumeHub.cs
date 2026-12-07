using System.Collections.Concurrent;
using AVCoders.Core;
using AVCoders.SignalR.Connections;
using Microsoft.Extensions.Logging;

namespace AVCoders.SignalR.Volume;

// SignalR only dispatches public instance methods, so hub methods must stay instance
// methods even when they touch no instance state - making them static breaks client calls.
#pragma warning disable S2325 // Methods should be static
public class VolumeHub() : GroupHub<IVolumeHub>(Connections)
{
    private static readonly ConcurrentDictionary<string, VolumeManager> VolumeManagers = new();

    public static HubConnections Connections { get; } = new(nameof(VolumeHub));

    // Resolved per use so the hub honours whatever LogBase.LoggerFactory consumers set at
    // startup, regardless of when this type is first touched. CreateLogger caches per category.
    private static ILogger Logger => LogBase.LoggerFactory.CreateLogger<VolumeHub>();

    public static void RegisterVolumeManager(string groupName, VolumeManager volumeManager)
    {
        VolumeManagers[groupName] = volumeManager;
        Connections.Register(groupName);
    }

    public List<string> GetGroups() => VolumeManagers.Keys.ToList();

    public async Task JoinGroup(string groupName)
    {
        await AddToGroup(groupName);
        if (!VolumeManagers.TryGetValue(groupName, out var volumeManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        await SendSnapshot(Clients.Caller, volumeManager);
    }

    internal static async Task SendSnapshot(IVolumeHub client, VolumeManager volumeManager)
    {
        await client.OnVolumeControlsChanged(volumeManager.VolumeControls);
    }

    public void SetVolumeLevel(string groupName, int index, ushort level)
    {
        if (!VolumeManagers.TryGetValue(groupName, out var volumeManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        Dispatch(groupName, "SetVolumeLevel", () =>
        {
            Logger.LogInformation("Setting volume level for {Group}[{Index}] to {Level}", groupName, index, level);
            volumeManager.SetVolumeLevel(index, level);
        });
    }

    public void SetVolumeMute(string groupName, int index, MuteState mute)
    {
        if (!VolumeManagers.TryGetValue(groupName, out var volumeManager))
        {
            ReportUnknownGroup(groupName);
            return;
        }
        Dispatch(groupName, "SetVolumeMute", () =>
        {
            Logger.LogInformation("Setting volume mute for {Group}[{Index}] to {Mute}", groupName, index, mute);
            volumeManager.SetVolumeMute(index, mute);
        });
    }

    // Commands are fire-and-forget: the hub method returns immediately so the client
    // gets a fast ack, the device work runs off the SignalR dispatch thread, and the
    // resulting state is pushed back via the IVolumeHub callbacks. Any exception is
    // logged here rather than lost on an unobserved Task.
    private void Dispatch(string groupName, string methodName, Action work)
    {
        ReportInvocation(methodName);
        _ = Task.Run(() =>
        {
            using (Logger.BeginScope(new Dictionary<string, object?>
                   {
                       ["Class"] = nameof(VolumeHub),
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
