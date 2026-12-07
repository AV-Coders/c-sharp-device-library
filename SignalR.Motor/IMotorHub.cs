using AVCoders.Motor;

namespace AVCoders.SignalR.Motor;

public interface IMotorHub
{
    Task OnMoveActionChanged(RelayAction action);
}
