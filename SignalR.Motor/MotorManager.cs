using AVCoders.Core;
using AVCoders.Motor;

namespace AVCoders.SignalR.Motor;

public class MotorManager : DeviceBase
{
    private readonly AVCoders.Motor.Motor _motor;
    public RelayAction CurrentMoveAction => _motor.CurrentMoveAction;

    public event Action<RelayAction>? OnMoveActionChanged;

    public MotorManager(AVCoders.Motor.Motor motor) : base(motor.Name, motor.CommunicationClient)
    {
        _motor = motor;
        _motor.OnMoveActionChanged += x => OnMoveActionChanged?.Invoke(x);
    }

    public override void PowerOn() => _motor.PowerOn();
    public override void PowerOff() => _motor.PowerOff();
    public void Raise() => _motor.Raise();
    public void Lower() => _motor.Lower();
}
