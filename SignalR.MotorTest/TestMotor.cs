using AVCoders.Core.Tests;
using AVCoders.Motor;

namespace AVCoders.SignalR.Motor.Tests;

public class TestMotor : AVCoders.Motor.Motor
{
    private const int TravelSeconds = 30;

    public int RaiseCallCount;
    public int LowerCallCount;

    public TestMotor(string name = "TestMotor", RelayAction powerOnAction = RelayAction.Lower)
        : base(name, powerOnAction, TravelSeconds, TestFactory.CreateCommunicationClient().Object)
    {
    }

    public void SetMoveActionForTest(RelayAction action) => CurrentMoveAction = action;

    public override void Raise() => RaiseCallCount++;
    public override void Lower() => LowerCallCount++;
    public override void Stop() { }
}
