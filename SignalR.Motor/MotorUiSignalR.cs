using AVCoders.Core;
using AVCoders.Motor;
using Microsoft.AspNetCore.SignalR;

namespace AVCoders.SignalR.Motor;

public class MotorUiSignalR : DeviceBase
{
    private readonly MotorManager _motorManager;
    private readonly IHubContext<MotorHub, IMotorHub> _hubContext;

    public MotorUiSignalR(MotorManager motorManager, IHubContext<MotorHub, IMotorHub> hubContext)
        : base(motorManager.Name, CommunicationClient.None)
    {
        _motorManager = motorManager;
        _hubContext = hubContext;

        MotorHub.RegisterMotorManager(Name, motorManager);
        _motorManager.OnMoveActionChanged += OnMoveActionChanged;
        SendTheStartingState();
    }

    private async void SendTheStartingState()
    {
        using (PushProperties("SendTheStartingState"))
        {
            try
            {
                await MotorHub.SendSnapshot(_hubContext.Clients.Group(Name), _motorManager);
            }
            catch (Exception e)
            {
                LogException(e, "Sending the starting state to the group failed");
            }
        }
    }

    private async void OnMoveActionChanged(RelayAction action) =>
        await _hubContext.Clients.Group(Name).OnMoveActionChanged(action);

    public override void PowerOn()
    {
        using (PushProperties("PowerOn"))
        {
            LogInformation("Turning on motor");
            _motorManager.PowerOn();
        }
    }

    public override void PowerOff()
    {
        using (PushProperties("PowerOff"))
        {
            LogInformation("Turning off motor");
            _motorManager.PowerOff();
        }
    }
}
