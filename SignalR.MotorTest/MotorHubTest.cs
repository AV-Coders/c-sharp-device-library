using AVCoders.SignalR.Connections;
using AVCoders.Core.Tests;
using AVCoders.Motor;

namespace AVCoders.SignalR.Motor.Tests;

public class MotorHubTest
{
    private readonly TestMotor _motor;
    private readonly MotorManager _manager;
    private readonly string _groupName;
    private readonly MotorHubTestHarness _harness;

    public MotorHubTest()
    {
        _groupName = $"hub-motor-{Guid.NewGuid()}";
        _motor = new TestMotor(_groupName);
        _manager = new MotorManager(_motor);
        MotorHub.RegisterMotorManager(_groupName, _manager);
        _harness = MotorHubTestHarness.CreateHub();
    }

    public static TheoryData<string, Action<MotorHub, string>, Func<TestMotor, bool>> Commands => new()
    {
        { "Raise", (hub, group) => hub.Raise(group), motor => motor.RaiseCallCount == 1 },
        { "Lower", (hub, group) => hub.Lower(group), motor => motor.LowerCallCount == 1 },
    };

    [Fact]
    public async Task JoinGroup_AddsCallerToGroupAndSendsState()
    {
        _motor.SetMoveActionForTest(RelayAction.Raise);

        await _harness.Hub.JoinGroup(_groupName);

        _harness.GroupsMock.Verify(g => g.AddToGroupAsync(
            It.IsAny<string>(), _groupName, It.IsAny<CancellationToken>()), Times.Once);
        _harness.CallerMock.Verify(c => c.OnMoveActionChanged(RelayAction.Raise), Times.Once);
    }

    [Fact]
    public async Task JoinGroup_UnknownGroup_DoesNotSendMotorState()
    {
        await _harness.Hub.JoinGroup($"missing-{Guid.NewGuid()}");

        _harness.CallerMock.Verify(c => c.OnMoveActionChanged(It.IsAny<RelayAction>()), Times.Never);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task Command_ReachesTheMotor(string command, Action<MotorHub, string> send, Func<TestMotor, bool> received)
    {
        send(_harness.Hub, _groupName);

        await Wait.UntilAsync(() => received(_motor), $"{command} did not reach the motor");
    }

    [Fact]
    public void Raise_UnknownGroup_DoesNotThrow()
    {
        _harness.Hub.Raise($"missing-{Guid.NewGuid()}");

        Assert.Equal(0, _motor.RaiseCallCount);
    }

    [Fact]
    public async Task JoinGroup_CountsTheConnectionInTheGroup()
    {
        await _harness.Hub.OnConnectedAsync();
        await _harness.Hub.JoinGroup(_groupName);

        Assert.Equal(1, MotorHub.Connections.Count(_groupName));
    }

    [Fact]
    public async Task OnDisconnectedAsync_RemovesTheConnectionFromTheGroup()
    {
        await _harness.Hub.OnConnectedAsync();
        await _harness.Hub.JoinGroup(_groupName);

        await _harness.Hub.OnDisconnectedAsync(null);

        Assert.Equal(0, MotorHub.Connections.Count(_groupName));
    }

    [Fact]
    public void RegisterMotorManager_ListsTheGroupInConnections()
    {
        Assert.Contains(new GroupConnections(_groupName, true, 0), MotorHub.Connections.GetSnapshot().Groups);
    }

    [Fact]
    public async Task JoinGroup_UnknownGroup_IsReported()
    {
        var unknown = $"missing-{Guid.NewGuid()}";
        await _harness.Hub.OnConnectedAsync();

        await _harness.Hub.JoinGroup(unknown);

        var request = Assert.Single(MotorHub.Connections.GetSnapshot().UnknownGroupRequests, r => r.Group == unknown);
        Assert.Equal(("MotorHub", "JoinGroup", _harness.ContextMock.Object.ConnectionId), (request.Hub, request.Method, request.ConnectionId));
        var issue = Assert.Single(MotorHub.Connections.GetOngoingIssues(), i => i.Key == HubConnections.UnknownGroupIssuePrefix + unknown);
        Assert.StartsWith($"JoinGroup from connection {request.ConnectionId} asked for group '{unknown}', which has nothing registered.", issue.Message);
        Assert.Equal(1, MotorHub.Connections.Count(unknown));
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void Command_UnknownGroup_IsReportedUnderItsName(string command, Action<MotorHub, string> send, Func<TestMotor, bool> _)
    {
        var unknown = $"missing-{Guid.NewGuid()}";

        send(_harness.Hub, unknown);

        Assert.Equal(command.Split(' ')[0], Assert.Single(MotorHub.Connections.GetSnapshot().UnknownGroupRequests, r => r.Group == unknown).Method);
    }
}
