using AVCoders.Motor;
using Microsoft.AspNetCore.SignalR;

namespace AVCoders.SignalR.Motor.Tests;

public class MotorUiSignalRTest
{
    private readonly TestMotor _motor;
    private readonly MotorManager _manager;
    private readonly Mock<IMotorHub> _groupClient = new();
    private readonly Mock<IHubClients<IMotorHub>> _hubClients = new();
    private readonly Mock<IHubContext<MotorHub, IMotorHub>> _hubContext = new();
    private readonly MotorUiSignalR _ui;

    public MotorUiSignalRTest()
    {
        _motor = new TestMotor($"UiMotor-{Guid.NewGuid()}");
        _manager = new MotorManager(_motor);
        _hubClients.Setup(c => c.Group(It.IsAny<string>())).Returns(_groupClient.Object);
        _hubContext.Setup(h => h.Clients).Returns(_hubClients.Object);

        _ui = new MotorUiSignalR(_manager, _hubContext.Object);
        _groupClient.Invocations.Clear();
        _hubClients.Invocations.Clear();
    }

    [Fact]
    public async Task ConnectionJoinedBeforeRegistration_ReceivesTheSnapshotWhenTheManagerRegisters()
    {
        var motor = new TestMotor($"LateMotor-{Guid.NewGuid()}");
        var manager = new MotorManager(motor);
        motor.SetMoveActionForTest(RelayAction.Lower);
        var groupClient = new Mock<IMotorHub>();
        _hubClients.Setup(c => c.Group(manager.Name)).Returns(groupClient.Object);
        var harness = MotorHubTestHarness.CreateHub();
        await harness.Hub.JoinGroup(manager.Name);

        _ = new MotorUiSignalR(manager, _hubContext.Object);

        harness.GroupsMock.Verify(g => g.AddToGroupAsync(
            It.IsAny<string>(), manager.Name, It.IsAny<CancellationToken>()), Times.Once);
        harness.CallerMock.VerifyNoOtherCalls();
        groupClient.Verify(c => c.OnMoveActionChanged(RelayAction.Lower), Times.Once);
        groupClient.VerifyNoOtherCalls();
    }

    public static TheoryData<string, Action<MotorUiSignalR>, Func<TestMotor, bool>> PowerCommands => new()
    {
        { "PowerOn", ui => ui.PowerOn(), motor => motor.LowerCallCount == 1 },
        { "PowerOff", ui => ui.PowerOff(), motor => motor.RaiseCallCount == 1 },
    };

    [Theory]
    [MemberData(nameof(PowerCommands))]
    public void PowerCommand_ReachesTheMotor(string command, Action<MotorUiSignalR> send, Func<TestMotor, bool> received)
    {
        send(_ui);

        Assert.True(received(_motor), $"{command} did not reach the motor");
    }

    [Fact]
    public void MotorMoveActionChange_NotifiesHubGroup()
    {
        _motor.SetMoveActionForTest(RelayAction.Raise);

        _hubClients.Verify(c => c.Group(_manager.Name), Times.AtLeastOnce);
        _groupClient.Verify(c => c.OnMoveActionChanged(RelayAction.Raise), Times.Once);
    }

    [Fact]
    public async Task Constructor_RegistersManagerWithHub()
    {
        var hub = MotorHubTestHarness.CreateHub();
        await hub.JoinGroup(_manager.Name);

        hub.GroupsMock.Verify(g => g.AddToGroupAsync(
            It.IsAny<string>(), _manager.Name, It.IsAny<CancellationToken>()), Times.Once);
        hub.CallerMock.Verify(c => c.OnMoveActionChanged(RelayAction.None), Times.Once);
    }
}
