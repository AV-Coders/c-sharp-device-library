using AVCoders.Motor;

namespace AVCoders.SignalR.Motor.Tests;

public class MotorManagerTest
{
    private readonly TestMotor _motor;
    private readonly MotorManager _manager;

    public MotorManagerTest()
    {
        _motor = new TestMotor();
        _manager = new MotorManager(_motor);
    }

    public static TheoryData<string, Action<MotorManager>, Func<TestMotor, bool>> Commands => new()
    {
        { "PowerOn", manager => manager.PowerOn(), motor => motor.LowerCallCount == 1 },
        { "PowerOff", manager => manager.PowerOff(), motor => motor.RaiseCallCount == 1 },
        { "Raise", manager => manager.Raise(), motor => motor.RaiseCallCount == 1 },
        { "Lower", manager => manager.Lower(), motor => motor.LowerCallCount == 1 },
    };

    [Theory]
    [MemberData(nameof(Commands))]
    public void Command_ReachesTheMotor(string command, Action<MotorManager> send, Func<TestMotor, bool> received)
    {
        send(_manager);

        Assert.True(received(_motor), $"{command} did not reach the motor");
    }

    [Fact]
    public void CurrentMoveAction_DefaultsToNone()
    {
        Assert.Equal(RelayAction.None, _manager.CurrentMoveAction);
    }

    [Fact]
    public void CurrentMoveAction_ReflectsMotorValue()
    {
        _motor.SetMoveActionForTest(RelayAction.Raise);

        Assert.Equal(RelayAction.Raise, _manager.CurrentMoveAction);
    }

    [Fact]
    public void MotorMoveActionChange_RaisesManagerOnMoveActionChanged()
    {
        var handler = new Mock<Action<RelayAction>>();
        _manager.OnMoveActionChanged += handler.Object;

        _motor.SetMoveActionForTest(RelayAction.Lower);

        handler.Verify(h => h.Invoke(RelayAction.Lower), Times.Once);
    }
}
